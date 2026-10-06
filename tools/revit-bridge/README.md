# Live testing through the Revit MCP bridge

C# snippets for `send_code_to_revit` (mcp-server-for-revit). The bridge runs them **inside a transaction on
the ACTIVE document** - so these snippets never change that document. The live test builds its own
throwaway workshared host in `%LOCALAPPDATA%\Temp\ABLinkDev`, links ACC models into it, and closes it
without saving. ACC is only read.

| Snippet | What it does |
|---|---|
| `status.cs` | Revit version and open documents (read-only). |
| `probe.cs` | Sign-in token, ACC hubs/projects, Revit's cloud regions (read-only). |
| `run-live.cs` | Set `project`, `modelA`, `modelB` (two small cloud models), then starts `DevHarness`. |
| `report.cs` | The report of the last live run (`...\ABLinkDev\report.txt`). |

1. `.\tools\devbuild.ps1 -N <n> -RevitVersion 2026` - Debug build 2.0.0.n into `...\ABLinkDev\v<n>`. Use a new
   `n` for every build loaded into the same Revit session (Revit never unloads an assembly), and set
   `string v = "<n>";` in the snippet.
2. `probe.cs`, then `run-live.cs`, then `report.cs` (the run happens in its own ExternalEvent after the
   snippet returns - linking downloads the models, so give it a minute).
