<p align="center"><img src="assets/logo.png" width="96" alt="AB Link Manager"></p>

# AB Link Manager

Link Autodesk Construction Cloud (ACC) models into Revit **in batches**, and manage **every link** in a
model from one window - including **Reload From ACC for many links at once**.

Part of the **AB Adv Tools** suite for Revit 2022 - 2027. A fork of
[BIM Link Manager](https://github.com/QuanZ827/bimlinkmanager) by **Zhequan Zhang**, extended by
**Abdullah Lotfy**. MIT licensed - see [LICENSE](LICENSE).

---

## What it does

**Link from ACC**
- Browse your hubs, projects and folders. Tick **Include subfolders** to list - and search - every model
  below a folder; select a top folder to search the whole project.
- Tick models, add them to the list, link them all in one go. The whole batch is **one Undo**; a model
  that fails is rolled back alone and reported, the others are kept.
- Models already linked are recognised by their cloud GUID (by name for local links) and cannot be queued twice.
- The host model itself and models saved in a newer Revit are not offered; a Revit column shows each model's release.
- Positioning (the four automatic placements of Revit's Link dialog), Overlay or Attachment, and
  **pin** the placed links.
- **Workset per link from a pattern you choose** - see below. Missing worksets are created.
- Revit's warnings (e.g. "shared coordinates not found") are collected per model instead of popping up.
- Export a CSV report of the run.

**Manage Links**
- Every Revit link in the model: status (loaded, unloaded, not found...), ACC or local/server path,
  type and instance worksets, placed copies, pinned, overlay/attachment.
- On the selected links: **Reload**, **Reload From ACC...**, **Unload**, **Unload for me**, **Workset...**,
  **Pin / Unpin**, **Overlay / Attachment**, **Select in model**, **Remove...**, **Export**, **Save as preset...**
- **Reload From ACC** for several links at once: choose the folder that holds the new models, links are
  matched by name (subfolders included), check or change every pairing, then reload them all - e.g. move
  links from a server path to ACC, or from WIP to Shared. Each link keeps its placement and workset.
- A result per link in the "Last action" column; links borrowed by another user are skipped and named.

**Presets**
- Save a link set - the models plus how to link them - as a `.ablinks` file (readable JSON). From the
  Link tab (the list you prepared) or from Manage Links (the cloud links already in a model).
- Keep presets in any folder - a shared one lets a team use the same set.
- Open a preset in another model: it shows which models are linked already, and **Link the missing models**
  links the rest with the preset's options. No ACC browsing needed - a preset holds each model's cloud identity.

**Model List**
- Writes the workshared cloud models of an ACC project - the whole project or one folder with everything below
  it - as the text list batch tools read (the format of Bird Tools' DynamoMultiplayer and Navis Exporter):
  `file:,Autodesk Docs://Project/Model.rvt,BIM 360 Model,projectGuid,modelGuid,,region`.
- Lists the original workshared cloud models; copies (Consumed / Shared packages, files copied between projects),
  everything inside a folder named "Consumed", cloud models without worksharing and uploaded .rvt files are left out. A details CSV beside the list shows
  every .rvt found and why it was listed or skipped.
- Or **export only the models you tick**, from any folders: exactly those are listed, copies and Consumed ones too
  (an uploaded .rvt has no GUIDs and cannot be ticked).
- Only reads ACC, so it works from any open model.

## The workset pattern

Type any text with tokens; the preview shows the result live, typos are flagged, and any row in the list
can still be overwritten by hand.

| Token | Becomes | `PRJ-ZZ-XX-M3-A-0001.rvt` in folder `Arch` |
|---|---|---|
| `{FileName}` | model name without `.rvt` | `PRJ-ZZ-XX-M3-A-0001` |
| `{Folder}` | ACC folder holding the model | `Arch` |
| `{Project}` | ACC project name | `Tower B` |
| `{Part1}`, `{Part2}`, ... | file name split at `-` and `_` (ISO 19650 fields) | `{Part5}` -> `A`, `{Part4}` -> `M3` |

Examples: `Z-Link-RVT-{FileName}` (default), `Link - {Part5}`, `{Project} - {Folder}`. The result is
always a name Revit accepts; separators left empty by a missing part are tidied away.

## How it works

Revit keeps your Autodesk sign-in in `SSONET.dll` (in the Revit program folder). AB Link Manager reads the
current token from it and calls the APS Data Management API - **same user, same permissions, no app
registration, nothing stored**. If you can open a cloud model in Revit, you can browse and link it here.
Links are created from the model's cloud identity (region + project GUID + model GUID).

This rests on an **undocumented** Revit component - the technique was published by
[ForgeExplorer](https://github.com/leyarx/ForgeExplorer) and packaged for batch linking by Zhequan Zhang.
Every step is checked and fails with a readable message; a future Revit may change it.

## Revit and ACC rules worth knowing

All checked live in Revit 2026.5 against real ACC projects:

- **ACC models link only into a host that is itself on ACC** (Revit API rule). Open the host from Autodesk Docs.
  Manage Links works in any model.
- **Reload, Reload From and Unload clear Revit's Undo history** (Revit's own behaviour - the window asks first).
  Everything else is one Undo.
- **A model is linked once per host.** Reload From onto a model that another link already loads is refused, with
  the name of that link.
- **Copies.** Design Collaboration "Consumed" packages link normally. A file copied into another project with
  ACC's Copy keeps the original's identity - linking it links the original, and if that is gone Revit waits
  minutes before failing. Such files are marked in the browser.
- **Closed worksets.** A link on a closed workset cannot be reloaded or edited; the result says which workset to open.
- **Partial permissions.** If you can only see some folders of a project, those folders appear at the top level.

## Install

Download `AB.LinkManager-<version>.msi` from Releases and run it. **Only me** (default) needs no
administrator rights; **Everyone** is for IT deployment. One package serves Revit 2022 - 2027. It replaces
BIM Link Manager 1.x if installed. Silent: `msiexec /i AB.LinkManager-<version>.msi /qn`.

## Build and reuse

```powershell
.\build\build-all.ps1               # self-test + Revit 2022-2027 into artifacts\Release\Revit<year>
.\build\build-installer.ps1         # dist\AB.LinkManager-<version>.msi (WiX 5 via the AB Adv Tools kit)
dotnet run --project tests\AB.LinkManager.Core.Tests
```

| Folder | |
|---|---|
| `src/AB.LinkManager.Core` | **Revit-free and reusable**: `AccClient` (APS hubs/projects/folders/models/versions - give it any token), `Json`, `WorksetPattern`, `LinkPreset`, `ReloadMatcher`, `Csv`. netstandard2.0, no packages. |
| `src/AB.LinkManager.Addin` | Revit add-in: `Revit/` (link catalog, creator, actions), `Acc/AutodeskSession` (the token), `Infrastructure/RevitTask` (await Revit API calls from a modeless window), `UI/` (window, four tabs, reusable `AccBrowser`). |
| `tests/` | Self-test of the Core, no test framework: `dotnet run`. |
| `tools/` | Icons, dev builds, live tests through the Revit MCP bridge (`tools/revit-bridge`). |
| `shared/ABAdvTools` | AB Adv Tools kit (vendored; edit it in the kit repository). |

Revit API references come from pinned [Nice3point](https://github.com/Nice3point/Revit.Api) reference
packages, so no Autodesk DLL is in this repository and no Revit is needed to build.

## Credits

- **Zhequan Zhang** - [BIM Link Manager](https://github.com/QuanZ827/bimlinkmanager), the original batch
  linker this project is forked from (MIT).
- **leyarx** - [ForgeExplorer](https://github.com/leyarx/ForgeExplorer), the session-token technique (MIT).
- **Abdullah Lotfy** - AB Link Manager: Manage Links, Reload From ACC, presets, workset patterns, AB Adv Tools suite.

Not affiliated with or endorsed by Autodesk. "Autodesk", "Revit" and "Autodesk Construction Cloud" are
trademarks of Autodesk, Inc.

The [demo of BIM Link Manager 1.1](docs/images/bim-link-manager-1.1-demo.gif) shows the original workflow.
