using System;
using System.Collections.Generic;
using System.Linq;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Core;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace AB.LinkManager.Addin.Revit
{
    /// <summary>
    /// Actions on existing links, each returning one result per link so the window can report exactly
    /// what happened. Must run in Revit's API context (see RevitTask).
    ///
    /// Two kinds of action, because Revit treats them differently:
    ///   * Reload / Reload From / Unload run OUTSIDE any transaction, and Revit clears the Undo history
    ///     when they run - the window warns before starting them.
    ///   * Remove / workset / pin / overlay-attachment are ordinary edits: one transaction, one Undo.
    /// </summary>
    internal static class LinkActions
    {
        // ================================================================== load family (no Undo)

        /// <summary>Reloads each link from where it is stored - for a cloud link, the latest version on ACC.</summary>
        public static List<LinkActionResult> Reload(Document doc, IEnumerable<long> typeIds, Action<int> progress = null)
        {
            var results = new List<LinkActionResult>();
            int done = 0;
            foreach (RevitLinkType type in Types(doc, typeIds))
            {
                results.Add(Load(type, () => type.Reload()));
                progress?.Invoke(++done);
            }
            return results;
        }

        /// <summary>Points each link at a different cloud model and loads it from there.</summary>
        public static List<LinkActionResult> ReloadFrom(Document doc, HostModel host, IEnumerable<ReloadTarget> targets, Action<int> progress = null)
        {
            var results = new List<LinkActionResult>();
            int done = 0;
            foreach (ReloadTarget target in targets)
            {
                var type = doc.GetElement(Compat.ToId(target.TypeId)) as RevitLinkType;
                if (type == null)
                {
                    results.Add(new LinkActionResult(target.TypeId, target.LinkName, false, "The link no longer exists."));
                    continue;
                }
                if (!Guid.TryParse(target.ProjectGuid, out Guid project) || !Guid.TryParse(target.ModelGuid, out Guid model))
                {
                    results.Add(new LinkActionResult(Compat.IdValue(type.Id), type.Name, false, "The chosen ACC file is not a Revit cloud model."));
                    continue;
                }

                if (!host.CanLinkFromAcc)
                {
                    results.Add(new LinkActionResult(Compat.IdValue(type.Id), type.Name, false, HostModel.NeedsCloudHost));
                    continue;
                }
                string region = host.RegionFor(target.Region);
                ModelPath path;
                try { path = ModelPathUtils.ConvertCloudGUIDsToCloudPath(region, project, model); }
                catch (Exception ex)
                {
                    results.Add(new LinkActionResult(Compat.IdValue(type.Id), type.Name, false, LinkCreator.ExplainCloudPathFailure(ex, region)));
                    continue;
                }
                // null workset configuration = open the same worksets the link had before.
                LinkActionResult result = Load(type, () => type.LoadFrom(path, null));
                results.Add(result.Ok ? new LinkActionResult(Compat.IdValue(type.Id), type.Name, true, "Now loaded from " + target.NewModelName + ".") : result);
                progress?.Invoke(++done);
            }
            return results;
        }

        /// <summary>Unloads links - for everyone, or (workshared models) only for this user.</summary>
        public static List<LinkActionResult> Unload(Document doc, IEnumerable<long> typeIds, bool forMeOnly)
        {
            var results = new List<LinkActionResult>();
            foreach (RevitLinkType type in Types(doc, typeIds))
            {
                try
                {
                    if (forMeOnly) type.UnloadLocally(new KeepCoordinatesAsTheyAre());
                    else type.Unload(new KeepCoordinatesAsTheyAre());
                    results.Add(new LinkActionResult(Compat.IdValue(type.Id), type.Name, true, forMeOnly ? "Unloaded for you." : "Unloaded."));
                }
                catch (Exception ex) { results.Add(Failed(Compat.IdValue(type.Id), type.Name, ex)); }
            }
            return results;
        }

        // ================================================================== edits (one Undo each)

        /// <summary>Deletes links: the link type and every placed instance.</summary>
        public static List<LinkActionResult> Remove(Document doc, IEnumerable<long> typeIds)
        {
            List<RevitLinkType> types = Types(doc, typeIds).ToList();
            return Edit(doc, "AB Link Manager - remove links", types, (type, t) =>
            {
                long id = Compat.IdValue(type.Id);
                string name = type.Name;
                doc.Delete(type.Id);
                return new LinkActionResult(id, name, true, "Removed.");
            });
        }

        /// <summary>Puts links (type and instances) on a workset, creating it if needed.</summary>
        public static List<LinkActionResult> SetWorkset(Document doc, IEnumerable<long> typeIds, string worksetName)
        {
            if (!doc.IsWorkshared) return new List<LinkActionResult> { new LinkActionResult(-1, "-", false, "The model is not workshared.") };
            string problem = WorksetNames.Problem(worksetName);
            if (problem != null) return new List<LinkActionResult> { new LinkActionResult(-1, "-", false, problem) };

            List<RevitLinkType> types = Types(doc, typeIds).ToList();
            bool created = false;
            List<LinkActionResult> results = Edit(doc, "AB Link Manager - set link workset", types, (type, t) =>
            {
                if (!created) { Worksets.CreateMissing(doc, new[] { worksetName }); created = true; }
                Workset workset = Worksets.Find(doc, worksetName);
                bool ok = Worksets.Assign(type, workset);
                foreach (RevitLinkInstance instance in Instances(doc, type)) ok &= Worksets.Assign(instance, workset);
                return new LinkActionResult(Compat.IdValue(type.Id), type.Name, ok, ok ? "On " + workset.Name + "." : "Revit did not allow moving it to " + workset.Name + ".");
            });
            return results;
        }

        public static List<LinkActionResult> SetPinned(Document doc, IEnumerable<long> typeIds, bool pinned)
        {
            return Edit(doc, pinned ? "AB Link Manager - pin links" : "AB Link Manager - unpin links", Types(doc, typeIds).ToList(), (type, t) =>
            {
                List<RevitLinkInstance> placed = Instances(doc, type);
                foreach (RevitLinkInstance instance in placed) instance.Pinned = pinned;
                return new LinkActionResult(Compat.IdValue(type.Id), type.Name, true, placed.Count == 0 ? "Not placed - nothing to pin." : (pinned ? "Pinned." : "Unpinned."));
            });
        }

        public static List<LinkActionResult> SetAttachment(Document doc, IEnumerable<long> typeIds, bool attachment)
        {
            return Edit(doc, "AB Link Manager - " + (attachment ? "attachment" : "overlay"), Types(doc, typeIds).ToList(), (type, t) =>
            {
                type.AttachmentType = attachment ? AttachmentType.Attachment : AttachmentType.Overlay;
                return new LinkActionResult(Compat.IdValue(type.Id), type.Name, true, attachment ? "Attachment." : "Overlay.");
            });
        }

        /// <summary>Selects the placed instances in Revit, so the user can zoom to them or check them.</summary>
        public static int Select(UIDocument uidoc, IEnumerable<long> typeIds)
        {
            var ids = new List<ElementId>();
            foreach (RevitLinkType type in Types(uidoc.Document, typeIds))
                ids.AddRange(Instances(uidoc.Document, type).Select(i => i.Id));
            uidoc.Selection.SetElementIds(ids);
            return ids.Count;
        }

        // ================================================================== helpers

        private static IEnumerable<RevitLinkType> Types(Document doc, IEnumerable<long> typeIds) =>
            typeIds.Select(id => doc.GetElement(Compat.ToId(id)) as RevitLinkType).Where(t => t != null);

        private static List<RevitLinkInstance> Instances(Document doc, RevitLinkType type) =>
            new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                .Where(i => i.GetTypeId() == type.Id).ToList();

        private static LinkActionResult Load(RevitLinkType type, Func<LinkLoadResult> load)
        {
            long id = Compat.IdValue(type.Id);
            string name = type.Name;
            try
            {
                LinkLoadResult result = load();
                bool ok = result != null && result.LoadResult == LinkLoadResultType.LinkLoaded;
                return new LinkActionResult(id, name, ok, ok ? "Loaded." : "Revit could not load it: " + (result?.LoadResult.ToString() ?? "no result") + ".");
            }
            catch (Exception ex) { return Failed(id, name, ex); }
        }

        /// <summary>
        /// Runs one edit per link inside a single transaction. Links another user has borrowed are
        /// reported and skipped (checked first, so the transaction is not rolled back by Revit).
        /// </summary>
        private static List<LinkActionResult> Edit(Document doc, string undoName, List<RevitLinkType> types,
                                                   Func<RevitLinkType, Transaction, LinkActionResult> edit)
        {
            var results = new List<LinkActionResult>();
            var editable = new List<RevitLinkType>();
            foreach (RevitLinkType type in types)
            {
                string owner = BorrowedBy(doc, type);
                if (owner != null) results.Add(new LinkActionResult(Compat.IdValue(type.Id), type.Name, false, "Borrowed by " + owner + " - ask them to synchronize and relinquish."));
                else editable.Add(type);
            }
            if (editable.Count == 0) return results;

            if (doc.IsWorkshared)
            {
                // Take ownership up front (outside the transaction, as Revit requires).
                var ids = editable.SelectMany(t => Instances(doc, t).Select(i => i.Id).Concat(new[] { t.Id })).ToList();
                try { WorksharingUtils.CheckoutElements(doc, ids); }
                catch (Exception ex) { Log.Warn("Checkout failed: " + ex.Message); }
            }

            var done = new List<LinkActionResult>();
            using (var t = new Transaction(doc, undoName))
            {
                t.Start();
                Failures failures = Failures.Attach(t);
                foreach (RevitLinkType type in editable)
                {
                    long id = Compat.IdValue(type.Id);
                    string name = type.Name;
                    try { done.Add(edit(type, t)); }
                    catch (Exception ex) { done.Add(Failed(id, name, ex)); }
                }
                if (t.Commit() != TransactionStatus.Committed)
                {
                    string why = failures.Errors.Count > 0 ? string.Join(" ", failures.Errors) : "Revit rolled the change back.";
                    done = done.Select(r => new LinkActionResult(r.TypeId, r.LinkName, false, why)).ToList();
                }
            }
            results.AddRange(done);
            return results;
        }

        private static string BorrowedBy(Document doc, Element element)
        {
            if (!doc.IsWorkshared) return null;
            try
            {
                if (WorksharingUtils.GetCheckoutStatus(doc, element.Id, out string owner) == CheckoutStatus.OwnedByOtherUser)
                    return string.IsNullOrEmpty(owner) ? "another user" : owner;
            }
            catch (Exception ex) { Log.Warn("Checkout status of " + element.Name + " not read: " + ex.Message); }
            return null;
        }

        private static LinkActionResult Failed(long typeId, string name, Exception ex)
        {
            Log.Error("Link action on " + name + " failed.", ex);
            return new LinkActionResult(typeId, name, false, ex.Message);
        }

        /// <summary>Unloading never writes changed shared coordinates back into the linked model.</summary>
        private sealed class KeepCoordinatesAsTheyAre : ISaveSharedCoordinatesCallback, ISaveSharedCoordinatesCallbackForUnloadLocally
        {
            public SaveModifiedLinksOptions GetSaveModifiedLinksOption(RevitLinkType link) => SaveModifiedLinksOptions.DoNotSaveLinks;

            public SaveModifiedLinksOptionsForUnloadLocally GetSaveModifiedLinksOptionForUnloadLocally(RevitLinkType link) =>
                SaveModifiedLinksOptionsForUnloadLocally.DoNotSaveLinks;
        }
    }

    /// <summary>One "Reload From" instruction: which link, and which cloud model it should now load.</summary>
    internal sealed class ReloadTarget
    {
        public long TypeId { get; set; }
        public string LinkName { get; set; }
        public string NewModelName { get; set; }
        public string Region { get; set; }
        public string ProjectGuid { get; set; }
        public string ModelGuid { get; set; }
    }
}
