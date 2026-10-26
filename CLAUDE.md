# AB Link Manager - working context

Revit add-in (2022-2027) to link ACC models in batches and manage every link in a model. Part of the AB Adv Tools
suite. **A fork of Zhequan Zhang's BIM Link Manager 1.1.0** (MIT, https://github.com/QuanZ827/bimlinkmanager),
extended by Abdullah Lotfy (GitHub `Al-Qublawi`). The kit is vendored in `shared/ABAdvTools` (canonical copy: private
repo `Al-Qublawi/AB.AdvTools.Kit` - change it there, then run its `tools/sync-kit.ps1 -All`).

## Source of truth: GitHub

- Repository: **`Al-Qublawi/AB.LinkManager.Revit`, private** (owner's choice, 2026-10-06). It carries the original
  author's full git history; remote `upstream` = the original repository.
- Start every session with `git pull`. Commit finished, verified work and push it to `main`.
- Nothing may live only on one PC: knowledge here, helper scripts in `tools/`. No absolute user-profile paths in
  committed files. Commits need a repo-local git identity (this PC has no global one).
- Private repo => the suite's release check gets 404 and stays silent. Do not create releases or make the repo
  public unless asked. A GitHub "forked from" label needs a public fork - the README and history say it instead.

## The owner's decisions (2026-10-06)

- Ownership: **keep Zhequan Zhang's copyright next to Abdullah Lotfy's** - LICENSE (both MIT lines), README, the
  About box (`App.Product.Details` + "Original project" action) and the window's credits line (`App.Credits`).
- Code: clean, simple, reusable. Revit-free logic in `AB.LinkManager.Core` (tested); windows touch the Revit API
  only through `RevitTask`; comments explain why.
- Features: Link from ACC (batch, one Undo, **workset name pattern the user can change** - tokens `{FileName}`
  `{Folder}` `{Project}` `{Part1..n}`, live preview, per-row override, saved in settings), Manage Links (reload,
  **Reload From ACC for many links at once**, unload, unload for me, workset, pin, overlay/attachment, select,
  remove, export, save as preset), Presets (`*.ablinks` JSON in a chosen - possibly shared - folder).
- Not chosen: linking into local hosts (impossible anyway, see below), Revit-version upgrade features.
- **Ask before EVERY decision, small ones too** (2026-10-13, his words: "Don't ever decide on something without
  my approval"): where a feature lives, what it includes, what to run in his Revit, where files go, commits and
  pushes. Offer the options and wait. Never touch the model he has open - live tests use background documents.
- Model List tab (2026-10-13, his choices): a tab in this add-in, not a separate one; **workshared originals
  only**, no option boxes; **never list anything inside a folder named "Consumed"**, original or not
  (`CloudModelList.IsInConsumedFolder`); shipped as 2.1.0.

## Layout

- `src/AB.LinkManager.Core` (netstandard2.0, no packages): `Acc/AccClient` (hubs, projects, top folders, folder
  contents, `FindFolderAsync` by path, `GetModelsBelowAsync` streaming walk, versions), `Acc/AccModels`, `Json`
  (own reader/writer - no System.Text.Json DLL beside Revit 2022-2024), `Links/WorksetPattern`, `LinkPreset`,
  `ReloadMatcher`, `ModelNames`, `WorksetNames`, `LinkRecords` (LinkInfo, LinkRequest, LinkActionResult), `Csv`,
  `Acc/CloudModelList` (the Bird Tools model list: which .rvt are listed, the line format, list + details files).
  Tests: `tests/AB.LinkManager.Core.Tests` (`dotnet run`, no framework).
- `src/AB.LinkManager.Addin` (net48 / net8.0-windows / net10.0-windows):
  - `Acc/AutodeskSession` - the SSONET.dll token (undocumented; ForgeExplorer technique).
  - `Infrastructure/RevitTask` - awaitable ExternalEvent bridge, created in `OnStartup`.
  - `Revit/` - `HostModel`, `LinkCatalog` (read), `LinkCreator` (batch link), `LinkActions` (everything else), `Worksets`.
  - `UI/` - `LinkManagerWindow` (modeless, owns busy/status), `LinkSession` (shared by tabs), `AccBrowser`
    (reusable), `LinkTab`, `ManageTab`, `PresetsTab`, `ModelListTab`, `ReloadFromWindow`, `Theme.xaml` (merged by each control).
  - `Diagnostics/DevHarness` (Debug only) - see Live test.
- `installer/LinkManager.msi.psd1` - kit .msi; **UpgradeCode = BIM Link Manager 1.x's** (B5835C9F-...), so it
  upgrades a 1.x per-user install in place. Version must stay above 1.1.0 (2.0.0 first).

## Revit / ACC facts checked live (Revit 2026.5, 2026-10-06)

- **The SSONET token must be read on Revit's main thread.** Reading it from a worker thread while the main
  thread waited on that worker deadlocked Revit (had to be killed). `AutodeskSession` marshals to the main
  dispatcher and reuses the token 2 min; DevHarness reads it once up front because it blocks the main thread.
- **Revit links ACC models only into a cloud host.** `RevitLinkType.Create` on a local host: "This Document is
  a not cloud model, cannot execute this operation." (`HostModel.CanLinkFromAcc`; UI disables linking.)
- **Cloud links are not external file references.** `GetExternalFileReference()` throws "This Element does not
  represent an external file". Identity is in `GetExternalResourceReferences()`: `InSessionPath`
  ("Autodesk Docs://Project/Folder/Model.rvt") and reference info `LinkedModelProjectId`, `LinkedModelModelId`,
  `LinkedModelRegion`, `ForgeDmProjectId`, `ForgeDmItemUrn`. No loaded version is exposed (no "out of date").
- `ModelPath.GetVersionUrn` is documented but not public. `ModelPathUtils.CloudRegionUS/EMEA` are obsolete in
  2026.3+; `GetAllCloudRegions()` = US, EMEA, AUS, GBR, JPN, CAN, DEU, IND - the same names APS hubs report, so
  the hub region is passed through (`HostModel.RegionFor`; a cloud host's own region wins).
- **Copies.** `attributes.extension.data.originalItemUrn` != item id marks a copy. Design Collaboration
  "Consumed" packages are copies with their OWN GUIDs and link normally. A file copied into ANOTHER project keeps
  the source's GUIDs (resolves to "Autodesk Docs://SourceProject/..."); if that original is gone or out of reach,
  `ConvertCloudGUIDsToCloudPath` takes ~7 minutes per model to fail ("central model is missing" /
  "unauthorized ... Haven't found the cloud model"). The browser flags such files in the host's own project
  (`ForeignIdentity`). Project "AGA P3.B SSA_Test 01" consists of such copies of "DIRIYAH SQUARE-AGA".
- **Never let Revit look for a cloud model it cannot open.** Asked to load the HOST itself as a link (or a copy
  whose original is out of reach), Revit's cloud service answers 403 and Revit then walks the whole ACC project
  folder by folder on its MAIN thread (journal: CloudResourceManager.GetFolderContentsAsync, ~0.5 s per folder)
  before "Haven't found the cloud model" - a 6-minute freeze in the owner's first test (2.0.0). Every target goes
  through `LinkSession.WhyNotLinkable`; the Revit layer refuses the host GUID too. Revit's journal
  (`%LOCALAPPDATA%\Autodesk\Revit\Autodesk Revit 2026\Journals`) records every window click (AddInJournaling) -
  the fastest way to reconstruct what a user did.
- A model is linked once per host: `LoadFrom` returns `LinkExists` when another link already loads it -
  `LinkActions.ReloadFrom` checks first and names the other link.
- Moving a link TYPE to another workset fails with "Links have the same name" when a link of the same name
  exists (local + cloud). `SetWorkset` falls back to moving the instances and says why.
- A link type on a closed workset: Reload/LoadFrom throw "...is in a closed workset" and Revit reports the link
  as plain Unloaded - `LinkCatalog` shows "In a closed workset", `LinkActions` explains which workset to open.
- `Reload`, `LoadFrom`, `Unload`, `UnloadLocally` run outside transactions and clear the Undo history. Unload
  for me works in cloud workshared hosts; Reload restores it.
- Partial ACC permissions: `topFolders` returns the highest folders the user can reach (e.g. "B028_MEPF") instead
  of "Project Files". `FindFolderAsync` paths start at whatever top folder is visible.
- Folder walk cost: 5,675 .rvt / ~1,700 folders took ~4 min (6 parallel reads). APS folder search returns tip
  versions 100 per page (~2.5 s/page, 650 KB) without folder paths - not a replacement. Hence the streaming walk.
- **Model list (2026-10-13).** `attributes.extension.data.modelType` is "multiuser" on every Revit Cloud
  Worksharing model ("singleuser" = cloud model without worksharing; none in this project); uploaded .rvt have
  no extension data. The owner's account sees no "Project Files" in DIRIYAH SQUARE-AGA but 58 top folders
  (Shared, 00_IFC -EIs, 02.0x_Package, Bxxx_MEPF...): "whole project" = `CloudModelList.WholeProjectRoots`.
  Whole walk: 2,753 .rvt in 107 s -> 331 originals (330 listed, 1 in a Consumed folder), 686 copies (404 in Shared), 1,736 uploaded. Lines
  are byte-identical to a list Bird Tools wrote (UTF-8 BOM, CRLF, no folders in the path, lower-case GUIDs).
  `...DR-A00-0027000.rvt` exists as two ORIGINAL models with different GUIDs, in `B027_MEPF` (v4) and in
  `B027_MEPF / Consumed` (v18; `Shared / B027_MEPF` holds a copy of that one) - a model saved into a Consumed
  folder is not a copy, which is why the Consumed-folder rule exists.

## Live test (how)

**With AB Revit MCP 1.6.0+ (preferred):** `tools/revit-bridge/README.md`, files in `tools/revit-bridge/ab-mcp` -
`revit_run_assembly_method` for `Probe` / `Start`, `revit_execute_code` (`"transaction": "none"`) with
`report.cs` unchanged. Needs the human to open the server flag and Code exec. Not yet run live this way.
The older way:

Revit open with a blank project active and the **Revit MCP Switch** on (`send_code_to_revit` runs inside a
transaction on the ACTIVE document - never change it). Snippets in `tools/revit-bridge/`.

1. `tools/devbuild.ps1 -N <n>` - Debug build 2.0.0.n into `%LOCALAPPDATA%\Temp\ABLinkDev\v<n>` (new n per load).
2. `probe.cs` (token, hubs, regions). `run-live.cs` (set project, host model, two models as "Folder/.../Name.rvt")
   starts `DevHarness.Start` in its own ExternalEvent: local host refused, cloud host opened in the background
   (never synced), link x2 with a pattern, catalog, duplicate skip, pin, attachment, workset, reload, unload,
   unload for me, Reload From (refused while linked, then A->B->A), remove. `report.cs` reads the result.
3. `DevHarness.ShowWindowForCloud` + `DemoAdd` + `RenderWindow` render the real window off screen to PNGs;
   `StartReloadFromLocal` repoints local links of the host to ACC and checks placement/workset/pin.
4. Model List: `DevHarness.StartModelList(project, folderPath or "", listPath)` runs the export on worker threads
   and reports in `modellist.txt`; `DemoModelList(topFolder, listPath)` runs the tab's own export (after the Save
   dialog) on the off-screen window - open the tab first with `RenderWindow`.
5. Baseline 2026-10-06 (host DIRIYAH SQUARE-AGA / B028_MEPF / ...CE-A00-0028000, links DR + EL): see CHANGELOG.

## Owner's hands-on test (2026-10-06, 2.0.0)

Installed for Everyone (ProgramData). Opened on DIRIYAH SQUARE-AGA ...DR-A00-0001000. Link tab: shared
coordinates + named workset "+link TEMP", added to the list. Manage Links > Reload From ACC on an AR link on a
CLOSED workset, highlighted the first model row (= the host) and Used it -> the 6-minute freeze above. Fixed in 2.0.1.
The journal also logs "Assembly version conflict" for the net8 build in Revit 2026.5 (.NET 10) - harmless, the
add-in loads; Worksets Manager shows the same.

## Not verified yet

- The owner has not used the window by hand. Revit 2022-2025 and 2027 live (they build). Presets end to end in
  the window. The MSI install over a real BIM Link Manager 1.x install.
