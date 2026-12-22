# Changelog

## 2.2.0 - 2026-12-22

**Model List: export only the models you tick**
- Tick models in any folder, then **Export the ticked models (n)...** - the same list and details CSV (project GUID,
  model GUID) as the other exports. Ticks are kept when another folder or project is opened.
- What you tick is what you get: copies, models in Consumed folders, cloud models without worksharing, models already
  linked and the open model can all be ticked; the Note column says what each one is. Uploaded .rvt files have no
  GUIDs and cannot be ticked. The whole-project and folder exports keep their rules.

**Manage Links: clearer errors**
- Manage Links > Workset: when the workset cannot be found after creating it, the result says so instead of
  "Object reference not set to an instance of an object".
- An unexpected error in any Manage Links action now points to the log file, and the log has the full details (where
  it happened), not only the message. The reported case itself was not reproduced - its log was not available.

## 2.1.0 - 2026-10-13

**Model List** (new tab)
- Writes the **workshared cloud models of an ACC project** as the text list batch tools read - the format of Bird
  Tools (DynamoMultiplayer, Navis Exporter): `file:,Autodesk Docs://Project/Model.rvt,BIM 360 Model,projectGuid,modelGuid,,region`.
- **Export the whole project** (every folder you can see) or **the selected folder** with everything below it.
  Works from any open model, local ones too - it only reads ACC. Stoppable.
- Listed: original workshared cloud models. Left out: copies (Design Collaboration Consumed / Shared packages,
  files copied between projects), **everything inside a folder named "Consumed"** (also an original saved
  there), cloud models without worksharing, uploaded .rvt files. A details CSV next to the list shows every
  .rvt found, its folder and why it was listed or skipped.
- Live on DIRIYAH SQUARE-AGA (Revit 2026.5): 58 top folders, 2,753 .rvt read in 107 s - 330 listed; 686 copies,
  1 model in a Consumed folder and 1,736 uploaded files skipped; lines identical to a list Bird Tools wrote for the same models.

## 2.0.1 - 2026-10-06

Fixes a 6-minute Revit freeze found in the owner's first hands-on test.

- **Reload From ACC could pick the open model itself** ("Use highlighted model" accepted any row). Revit's cloud
  service refuses that (403) and Revit then searched the whole ACC project folder by folder on its main thread
  before failing - 6 minutes, model unchanged. Now one rule (`LinkSession.WhyNotLinkable`) decides which models
  can be used, for the Link tab, the Reload From picker and its matching: never the host itself, an uploaded
  file, a model from a newer Revit, or a file copied from another project. The Revit layer refuses the host as a
  target as well.
- Reload, Reload From and Unload refuse a link on a **closed workset** at once, naming the workset to open,
  instead of letting Revit go to ACC first.
- An ACC link that is not loaded (e.g. on a closed workset) shows "Autodesk Docs (path shown once the link is
  loaded)" instead of an empty path.

## 2.0.0 - 2026-10-06 - AB Link Manager

First release as **AB Link Manager**, a fork of Zhequan Zhang's BIM Link Manager 1.1.0, extended by Abdullah Lotfy
and joined to the AB Adv Tools suite. Revit 2022 - 2027. Its installer replaces BIM Link Manager 1.x.

**Link from ACC**
- Workset per link from a **pattern you type** (`{FileName}`, `{Folder}`, `{Project}`, `{Part1}`...), live
  preview, typo warnings, per-row override, remembered between sessions. Or one named workset, or the active one.
- **Include subfolders**: every model below a folder, streamed as folders are read and stoppable; select a top
  folder to search the whole project.
- The whole batch is **one Undo**; a model that fails is rolled back alone. Placed links can be pinned.
- Revit warnings are collected per model; CSV report of the run.
- Already-linked models are recognised by cloud identity (by name for local links); the host itself is never
  offered; models saved in a newer Revit cannot be ticked; a "Revit" column shows each model's release.
- Clear message when the host is not on ACC (Revit links ACC models only into cloud hosts).

**Manage Links** (new)
- Every link with status, source, full ACC or file path, worksets, placed/pinned, overlay/attachment.
- Reload, **Reload From ACC for many links at once** (matched by name in a folder you choose, every pairing
  reviewable - e.g. local `Z:\` links to ACC), Unload, Unload for me, Workset, Pin/Unpin, Overlay/Attachment,
  Select in model, Remove, Export, Save as preset. A result per link.

**Presets** (new)
- Save link sets (models + how to link them) as `.ablinks`; keep them in any folder, e.g. a shared one; link the
  missing models of a preset into another model in one click.

**Under the hood**
- Revit-free, tested `AB.LinkManager.Core` (APS client, JSON, patterns, presets, matching, CSV) - no extra DLLs.
- The sign-in token is read on Revit's main thread and refreshed when ACC refuses it.
- Live test in Revit 2026.5 against real ACC models: **43/43 passed** (link x2 with a pattern into a cloud host,
  catalog by cloud identity, duplicate skip, pin, attachment, workset with same-name fallback, reload, unload,
  unload for me, Reload From refused while the target is linked, A->B->A, remove; local host refused). Reload From
  ACC of two real local links kept placement, workset and pin.

## 1.x - BIM Link Manager by Zhequan Zhang

See https://github.com/QuanZ827/bimlinkmanager/releases (1.0.0 - 1.1.0, June 2026).
