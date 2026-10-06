# Changelog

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
