using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace CsAgent.Core.Agent;

/// <summary>
/// <c>--read-only</c>: the agent can look but not change anything. It is a list of ALLOWED tools, so a tool added
/// later is refused until someone decides that it only reads. The refused tools are not described to the model, and
/// are blocked if it calls them anyway; <c>--yes</c> does not lift this. MCP servers are not connected at all: nobody
/// can tell what their tools do, and a stdio server is a program.
/// Set once at start-up from the command line, like <see cref="ToolSelector"/>.
/// </summary>
public static class ReadOnlyMode
{
    public static bool Enabled { get; private set; }
    public static void Configure(bool enabled) => Enabled = enabled;
    internal static void Reset() => Enabled = false;

    public static readonly IReadOnlySet<string> AllowedTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "read_file", "read_json", "list_dir", "tree", "search_files", "parse_output", "read_msg",
        "git_status", "git_diff", "git_log", "git_branch",
        "web_search", "fetch_url",
    };

    /// <summary>True when the mode is on and this tool (native, MCP or unknown) is not in the list.</summary>
    public static bool Refuses(string toolName) => Enabled && !AllowedTools.Contains(toolName);

    public static string Refusal(string toolName) =>
        $"Error: {toolName} - refused, this session is read-only (--read-only). Nothing was changed. " +
        "Do not try another way: put the result in your answer instead.";

    /// <summary>The definitions sent to the model: they are few, so all of them at every step, without <c>enable_tools</c>.</summary>
    public static readonly JsonArray ToolDefinitions = new(ToolDispatcher.ToolDefinitions
        .Where(t => AllowedTools.Contains(t!["function"]!["name"]!.GetValue<string>()))
        .Select(t => t!.DeepClone()).ToArray());

    public const string BannerLine = "Read-only: ON (the agent cannot change anything; MCP servers are not used)";

    private const string NoticeTitle = "\n\n## READ-ONLY SESSION";

    /// <summary>
    /// Tells the model, at the end of the system message. The conversation is saved and may be resumed without the
    /// option (or the other way round), so the notice is removed when the mode is off.
    /// </summary>
    public static void UpdateSystemMessage(JsonArray messages)
    {
        if (messages.Count == 0 || messages[0]?["role"]?.GetValue<string>() != "system"
            || messages[0]!["content"] is not JsonValue v || !v.TryGetValue<string>(out var text)) return;

        var at = text.IndexOf(NoticeTitle, StringComparison.Ordinal);
        if (at < 0 && !Enabled) return;
        if (at >= 0) text = text[..at];
        if (Enabled)
            text += NoticeTitle + "\n\nThis overrides everything above. You can only read. Your only tools are: "
                + string.Join(", ", AllowedTools)
                + ". You cannot write, move or delete files, run commands, commit, or send anything, and asking for "
                + "approval does not change that. When a change is needed, describe it in your answer.";
        messages[0]!["content"] = text;
    }

    /// <summary>
    /// True when the address is this computer. fetch_url only sends GET requests, but a program listening here may act
    /// on one: <c>csagent --ui</c> runs an agent, with every tool, on <c>GET /api/chat?prompt=...</c>.
    /// </summary>
    public static async Task<bool> IsThisComputerAsync(Uri uri)
    {
        if (uri.IsLoopback) return true;
        IPAddress[] targets;
        try
        {
            targets = IPAddress.TryParse(uri.DnsSafeHost, out var literal)
                ? new[] { literal } : await Dns.GetHostAddressesAsync(uri.DnsSafeHost);
        }
        catch (SocketException) { return false; }   // unknown here: only a company proxy can reach it
        var own = NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address).ToHashSet();
        return targets.Select(ip => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip)
            .Any(ip => IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || own.Contains(ip));
    }
}
