# CsAgent 0.9.24 — notes de version

La version 0.9.24 ajoute un mode lecture seule : avec `--read-only`, l'agent peut lire des fichiers, l'état d'un dépôt git et des pages web, mais ne peut rien modifier. Il sert par exemple à lancer plusieurs relectures en même temps sans qu'elles se gênent.

- [Résumé](#résumé)
- [Notes de mise à jour](#notes-de-mise-à-jour)
- [Lecture seule : --read-only](#lecture-seule----read-only)
- [Limites](#limites)
- [Tests](#tests)

## Résumé

| Domaine | Ce qui change |
|---|---|
| Option | `--read-only` : 13 outils de lecture permis, tous les autres cachés au modèle et bloqués, même avec `--yes` |
| API | L'agent s'arrête quand le client ferme la connexion (bouton **Arrêter** de FlowPortal) ; ce changement date du 29 novembre et n'était dans aucune version |
| Code | `Core/Agent/ReadOnlyMode.cs` (nouveau), `Core/Agent/CodingAgent.cs`, `Core/Agent/ToolDispatcher.cs`, `GitTools.cs`, `NetworkTools.cs`, `Shared/HttpClients.cs`, `Shared/ArgumentParser.cs`, `Shared/HelpDisplay.cs`, `Program.cs`, démarrage des quatre modes |
| Tests | 375 tests (+9) : `Tests/ReadOnlyModeTests.cs` (nouveau) |

## Notes de mise à jour

1. **Rien à faire** : `--read-only` est désactivé par défaut et rien ne change sans lui.
2. Une version plus ancienne **ignore cette option sans le dire** et garde tous ses outils. Un programme qui compte dessus doit d'abord vérifier que `csagent --help` contient `--read-only`.

## Lecture seule : --read-only

Outils permis : `read_file`, `read_json`, `list_dir`, `tree`, `search_files`, `parse_output`, `read_msg`, `git_status`, `git_diff`, `git_log`, `git_branch`, `web_search`, `fetch_url`.

- C'est une liste d'outils **permis** : un outil ajouté plus tard est refusé tant que personne ne l'y a mis.
- Les 13 outils sont envoyés au modèle à chaque étape, sans `enable_tools`. Un appel à un autre outil reçoit un refus qui demande de donner le résultat dans la réponse. Aucun accord n'est demandé.
- Le message système dit au modèle que la session est en lecture seule. Cette mention disparaît si la session est reprise sans l'option.
- Les serveurs MCP ne sont pas contactés par l'agent.
- `git_status` et `git_diff` ne mettent plus à jour l'index de git au passage.
- `fetch_url` refuse les adresses de ce PC, y compris après une redirection : un programme local peut agir sur une simple lecture. `csagent --ui`, par exemple, lance un agent avec tous ses outils sur `GET /api/chat?prompt=…`.

## Limites

- CSAgent écrit toujours son dossier de mémoire (`--no-save` l'évite) et les suivis `--task`.
- `web_search` et `fetch_url` ne modifient rien sur le PC, mais envoient une adresse à l'extérieur.
- En mode API, `/api/audio` enregistre toujours ce que le client envoie : c'est le client qui écrit, pas l'agent.
- Avec `--workflow`, seules les étapes `agent` sont en lecture seule ; CSFlow exécute les autres lui-même.

## Tests

Neuf nouveaux tests dans `Tests/ReadOnlyModeTests.cs` : outils proposés au modèle, appels forcés (`sh`, `write_file`, `copy_file`, outil MCP…) refusés sans demande d'accord et sans rien écrire, tous les autres outils refusés un par un, serveur MCP jamais contacté, session reprise sans l'option, index git intact, adresses de ce PC refusées. Le refus après une redirection a été vérifié à la main, sans test automatique.
