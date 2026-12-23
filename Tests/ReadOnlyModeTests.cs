using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using CsAgent.Core.Agent;
using CsAgent.Services;
using CsAgent.Shared;

namespace CsAgent.Tests;

static partial class Tests
{
    // ═════════════════════════ --read-only: the agent can look, not change ═════════════════════════
    static async Task ReadOnlyModeGroup()
    {
        Group("Read-only mode (--read-only)");

        static HashSet<string> Names(JsonArray a) => a.Select(t => t!["function"]!["name"]!.GetValue<string>()).ToHashSet();
        static HashSet<string> Sent(JsonNode req) => Names(req["tools"]!.AsArray());
        static string SystemText(JsonNode req) => Content(req["messages"]![0]);
        static List<string> ToolResults(JsonNode req) => req["messages"]!.AsArray()
            .Where(m => m!["role"]!.GetValue<string>() == "tool").Select(Content).ToList();

        // Runs the body in its own folder, holding one file, with the mode on; everything is put back afterwards.
        Func<Func<string, Task<string?>>, Func<Task<string?>>> ReadOnly = body => async () =>
        {
            var prev = Directory.GetCurrentDirectory();
            var dir = Tmp();
            Directory.SetCurrentDirectory(dir);
            ReadOnlyMode.Configure(true);
            try
            {
                await File.WriteAllTextAsync(Path.Combine(dir, "notes.txt"), "original");
                return await body(dir);
            }
            finally { ReadOnlyMode.Reset(); Directory.SetCurrentDirectory(prev); }
        };

        // A run where the model makes these calls, one per step, then answers. Returns its requests.
        static async Task<List<JsonNode>> Run((string Tool, string Args)[] calls, SilentObserver? observer = null,
            bool confirm = false, string? mcpUrl = null, JsonArray? messages = null)
        {
            int n = 0;
            using var mock = new MockLlm
            {
                Handler = req => MockLlm.IsDistill(req) ? (200, MockLlm.Text("{}"), 0)
                    : n < calls.Length ? (200, MockLlm.ToolCall(calls[n].Tool, calls[n].Args, "c" + ++n), 0)
                    : (200, MockLlm.Text("done"), 0)
            };
            messages ??= new JsonArray { CodingAgent.SystemMessage(false), JsonHelpers.Message("user", "git commit and zip the web page, then mail it") };
            using var agent = new CodingAgent("k", mock.BaseUrl, "m", new AgentOptions(Confirm: confirm, Distill: false),
                observer ?? new SilentObserver(), mcpUrl, new HybridMemoryManager(new SemanticMemory(), new ExactMemory()));
            await agent.RunAsync(messages, "agent_memory");
            return mock.Requests.ToList();
        }

        await T("--read-only is parsed, off by default, and is not taken for the memory file", async () =>
        {
            Assert(!ArgumentParser.Parse(Array.Empty<string>()).ReadOnly, "on by default");
            var a = ArgumentParser.Parse(new[] { "--api", "--read-only", "--yes", "mem1" });
            Assert(a.ReadOnly && a.AutoApprove && a.MemoryFile == "mem1", $"{a.ReadOnly}/{a.AutoApprove}/{a.MemoryFile}");
            await Task.CompletedTask; return "ok";
        });

        await T("every allowed tool exists, and none of them is one that asks for confirmation", async () =>
        {
            var native = Names(ToolDispatcher.ToolDefinitions);
            Assert(ReadOnlyMode.AllowedTools.All(native.Contains), "unknown: " + string.Join(",", ReadOnlyMode.AllowedTools.Except(native)));
            Assert(!ReadOnlyMode.AllowedTools.Any(ToolDispatcher.IsDestructive), "a destructive tool is allowed");
            Assert(!ReadOnlyMode.Refuses("sh"), "the mode is off: nothing is refused");
            await Task.CompletedTask; return ReadOnlyMode.AllowedTools.Count + " tools";
        });

        await T("the model is offered the allowed tools only, whatever the request says, and the system message says so", ReadOnly(async _ =>
        {
            var reqs = await Run(Array.Empty<(string, string)>());
            Assert(Sent(reqs[0]).SetEquals(ReadOnlyMode.AllowedTools), string.Join(",", Sent(reqs[0])));
            Assert(SystemText(reqs[0]).Contains("## READ-ONLY SESSION"), "no notice");
            return "ok";
        }));

        await T("forced calls to sh, write_file, copy_file... are refused without asking, and nothing is written", ReadOnly(async dir =>
        {
            var observer = new SilentObserver();
            var reqs = await Run(new[]
            {
                ("sh", "{\"cmd\":\"echo x > sh.txt\"}"),
                ("run_terminal", "{\"cmd\":\"echo x > term.txt\"}"),
                ("write_file", "{\"path\":\"write.txt\",\"content\":\"x\"}"),
                ("copy_file", "{\"source\":\"notes.txt\",\"destination\":\"copy.txt\"}"),
                ("delete_file", "{\"path\":\"notes.txt\"}"),
                ("mcp_anything", "{}"),
                ("enable_tools", "{\"group\":\"terminal\"}"),
            }, observer, confirm: true);
            var results = ToolResults(reqs[^1]);
            Assert(results.Count == 7 && results.All(r => r.Contains("read-only")), string.Join(" | ", results));
            Assert(observer.ConfirmCount == 0, "a confirmation was asked");
            Assert(reqs.All(r => Sent(r).SetEquals(ReadOnlyMode.AllowedTools)), "a refused call switched its group on");
            var files = Directory.GetFiles(dir).Select(Path.GetFileName).ToList();
            Assert(files.Count == 1 && File.ReadAllText(Path.Combine(dir, "notes.txt")) == "original", string.Join(",", files));
            return "7 refused";
        }));

        await T("every other native tool is refused by the dispatcher itself; the allowed ones still work", ReadOnly(async _ =>
        {
            foreach (var name in Names(ToolDispatcher.ToolDefinitions).Except(ReadOnlyMode.AllowedTools).Append("tool_of_tomorrow"))
            {
                var r = await ToolDispatcher.DispatchAsync(name, "{}", false);
                Assert(r == ReadOnlyMode.Refusal(name), name + ": " + r);
            }
            Assert((await ToolDispatcher.DispatchAsync("read_file", "{\"path\":\"notes.txt\"}", false)).Contains("original"), "read_file");
            Assert((await ToolDispatcher.DispatchAsync("search_files", "{\"pattern\":\"orig\"}", false)).Contains("notes.txt"), "search_files");
            return "ok";
        }));

        await T("an MCP server given on the command line is not even contacted", ReadOnly(async _ =>
        {
            using var server = new MockMcp();
            var reqs = await Run(new[] { ("mcp_get_weather", "{}") }, mcpUrl: server.Url);
            Assert(server.Calls.Count == 0 && ToolResults(reqs[^1])[0].Contains("read-only"), "calls=" + server.Calls.Count);
            Assert(!Sent(reqs[0]).Any(n => n.StartsWith("mcp_")), "MCP tools offered");
            return "ok";
        }));

        await T("a session resumed without the option loses the notice, and gets it back only once with it", ReadOnly(async _ =>
        {
            var msgs = new JsonArray { CodingAgent.SystemMessage(false) };
            var before = Content(msgs[0]);
            ReadOnlyMode.UpdateSystemMessage(msgs);
            ReadOnlyMode.UpdateSystemMessage(msgs);
            Assert(Content(msgs[0]).Split("## READ-ONLY SESSION").Length == 2, "notice repeated");
            ReadOnlyMode.Reset();
            ReadOnlyMode.UpdateSystemMessage(msgs);
            Assert(Content(msgs[0]) == before, "notice left behind");
            await Task.CompletedTask; return "ok";
        }));

        await T("git_status does not rewrite the index", ReadOnly(async dir =>
        {
            void Git(string args)
            {
                using var p = Process.Start(new ProcessStartInfo("git", args) { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true })!;
                p.StandardOutput.ReadToEnd(); p.WaitForExit();
                Assert(p.ExitCode == 0, "git " + args);
            }
            Git("init -q"); Git("add notes.txt");
            var index = Path.Combine(dir, ".git", "index");
            // Same content, other date: git would normally note the new date in the index.
            File.SetLastWriteTimeUtc(Path.Combine(dir, "notes.txt"), DateTime.UtcNow.AddHours(-1));
            var before = File.ReadAllBytes(index);
            Assert((await ToolDispatcher.DispatchAsync("git_status", "{}", false)).StartsWith("OK"), "git_status failed");
            Assert(File.ReadAllBytes(index).SequenceEqual(before), "read-only: the index was rewritten");
            ReadOnlyMode.Reset();
            await ToolDispatcher.DispatchAsync("git_status", "{}", false);
            Assert(!File.ReadAllBytes(index).SequenceEqual(before), "the test proves nothing: git did not refresh the index");
            return "ok";
        }));

        await T("fetch_url does not reach a program of this computer (a csagent --ui would run an agent on a GET)", ReadOnly(async _ =>
        {
            using var local = new TcpListener(IPAddress.Loopback, 0);
            local.Start();
            int port = ((IPEndPoint)local.LocalEndpoint).Port;
            foreach (var host in new[] { "localhost", "127.0.0.1", "127.0.0.2", "[::1]", "[::ffff:127.0.0.1]", "0.0.0.0", "2130706433", Dns.GetHostName() })
            {
                var r = await ToolDispatcher.DispatchAsync("fetch_url", $"{{\"url\":\"http://{host}:{port}/api/chat?prompt=x\"}}", false);
                Assert(r.Contains("running on this computer"), host + ": " + r);
            }
            Assert(!local.Pending(), "a connection was made");
            Assert(!await ReadOnlyMode.IsThisComputerAsync(new Uri("http://192.0.2.1/")), "another computer is refused");
            return "ok";
        }));
    }
}
