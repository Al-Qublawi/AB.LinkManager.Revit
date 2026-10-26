# Live testing through a Revit MCP bridge

The live test builds its own throwaway workshared host in `%LOCALAPPDATA%\Temp\ABLinkDev`, links ACC models into
it, and closes it without saving. ACC is only read; the model the user has open is never touched.

`.\tools\devbuild.ps1 -N <n> -RevitVersion 2026` - Debug build 2.0.0.n into `...\ABLinkDev\v<n>`. Use a new `n`
for every build loaded into the same Revit session (Revit never unloads an assembly).

## With AB Revit MCP 1.6.0+ (preferred) - `ab-mcp\`

The human opens the gates for the test session: the server's `--allow-code-execution` flag and **Code exec** in
Revit (AB Adv Tools > MCP Bridge; off again when Revit closes). Each call needs `"confirm": true` once the
human approved that run.

| Step | How |
|---|---|
| Open documents (read-only) | `revit_list_open_documents`. |
| Sign-in and ACC (read-only) | `revit_run_assembly_method` with the `arguments` of `ab-mcp\probe.json` (replace `<N>`). |
| Start the live run | `revit_run_assembly_method` with `ab-mcp\run-live.json` - set the project, folder and two small cloud models first. `Start` returns at once; the test runs in its own ExternalEvent and downloads the models, so give it a minute. |
| The report | `revit_execute_code` with the text of `report.cs` (unchanged - it works on both bridges) and `"transaction": "none"`. |

`revit_run_assembly_method` loads the dev build from bytes (with its .pdb), loads `AB.LinkManager.Core` beside
it on demand, reuses the same bytes, and refuses a rebuild that kept its version. Not yet run live through
AB MCP.

## With mcp-servers-for-revit (`send_code_to_revit`, older)

C# snippets for `send_code_to_revit`. That bridge runs them **inside a transaction on the ACTIVE document** -
so these snippets never change that document.

| Snippet | What it does |
|---|---|
| `status.cs` | Revit version and open documents (read-only). |
| `probe.cs` | Sign-in token, ACC hubs/projects, Revit's cloud regions (read-only). |
| `run-live.cs` | Set `project`, `modelA`, `modelB` (two small cloud models), then starts `DevHarness`. |
| `report.cs` | The report of the last live run (`...\ABLinkDev\report.txt`). |

Run `probe.cs`, then `run-live.cs`, then `report.cs`, setting `string v = "<n>";` in each snippet.
