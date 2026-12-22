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
    ///   * Remove / workset / pin / overlay-attachment are ordinary edits: one Undo for the whole action,
    ///     but each link in its own transaction inside it, so a link Revit refuses does not undo the others.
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
                results.Add(OnClosedWorkset(type) ?? Load(type, () => type.Reload()));
                progress?.Invoke(++done);
            }
            return results;
        }

        /// <summary>Points each link at a different cloud model and loads it from there.</summary>
        public static List<LinkActionResult> ReloadFrom(Document doc, HostModel host, IEnumerable<ReloadTarget> targets, Action<int> progress = null)
        {
            var results = new List<LinkActionResult>();
            List<LinkInfo> existing = LinkCatalog.Read(doc);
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
                LinkActionResult closed = OnClosedWorkset(type);
                if (closed != null) { results.Add(closed); continue; }

                // Never the host itself: Revit's cloud service refuses it (403) and Revit then searches the
                // whole ACC project for minutes on its main thread before failing (seen live).
                if (string.Equals(target.ModelGuid, host.CloudModelGuid, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(new LinkActionResult(Compat.IdValue(type.Id), type.Name, false, "That is the model you have open - a model cannot be linked into itself."));
                    continue;
                }

                // Revit loads a model once per host (LinkLoadResultType.LinkExists) - say so before trying.
                LinkInfo other = existing.FirstOrDefault(l => l.TypeId != target.TypeId && l.IsCloudModel(target.ProjectGuid, target.ModelGuid));
                if (other != null)
                {
                    results.Add(new LinkActionResult(Compat.IdValue(type.Id), type.Name, false, AlreadyLinkedAs(other.Name)));
                    continue;
                }
                string region = host.RegionFor(target.Region);
                ModelPath path;
                try { path = ModelPathUtils.ConvertCloudGUIDsToCloudPath(region, project, model); }
                catch (Exception ex)
                {
                    Log.Warn("Cloud path for " + type.Name + " not found.", ex);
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
                LinkActionResult closed = OnClosedWorkset(type);
                if (closed != null) { results.Add(closed); continue; }
                try
                {
                    if (forMeOnly) type.UnloadLocally(new KeepCoordinatesAsTheyAre());
                    else type.Unload(new KeepCoordinatesAsTheyAre());
                    results.Add(new LinkActionResult(Compat.IdValue(type.Id), type.Name, true, forMeOnly ? "Unloaded for you." : "Unloaded."));
                }
                catch (Exception ex) { results.Add(new LinkActionResult(Compat.IdValue(type.Id), type.Name, false, Explain(type, ex))); }
            }
            return results;
        }

        // ================================================================== edits (one Undo each)

        /// <summary>Deletes links: the link type and every placed instance.</summary>
        public static List<LinkActionResult> Remove(Document doc, IEnumerable<long> typeIds)
        {
            List<RevitLinkType> types = Types(doc, typeIds).ToList();
            return Edit(doc, "AB Link Manager - remove links", types, type =>
            {
                long id = Compat.IdValue(type.Id);
                string name = type.Name;
                doc.Delete(type.Id);
                return new LinkActionResult(id, name, true, "Removed.");
            });
        }

        /// <summary>
        /// Puts links - type and placed instances - on a workset, creating it if needed. When Revit refuses to
        /// move a link TYPE (seen live: "Links have the same name" when a local and a cloud link share a name),
        /// the instances are still moved and the result says why the type stayed.
        /// </summary>
        public static List<LinkActionResult> SetWorkset(Document doc, IEnumerable<long> typeIds, string worksetName)
        {
            if (!doc.IsWorkshared) return new List<LinkActionResult> { new LinkActionResult(-1, "-", false, "The model is not workshared.") };
            string problem = WorksetNames.Problem(worksetName);
            if (problem != null) return new List<LinkActionResult> { new LinkActionResult(-1, "-", false, problem) };

            return Edit(doc, "AB Link Manager - set link workset", Types(doc, typeIds).ToList(),
                prepare: () => Worksets.CreateMissing(doc, new[] { worksetName }),
                edit: type =>
                {
                    Workset workset = Worksets.FindRequired(doc, worksetName);
                    bool ok = Worksets.Assign(type, workset);
                    foreach (RevitLinkInstance instance in Instances(doc, type)) ok &= Worksets.Assign(instance, workset);
                    return new LinkActionResult(Compat.IdValue(type.Id), type.Name, ok, ok ? "On " + workset.Name + "." : "Revit did not allow moving it to " + workset.Name + ".");
                },
                fallback: (type, refused) =>
                {
                    Workset workset = Worksets.FindRequired(doc, worksetName);
                    List<RevitLinkInstance> placed = Instances(doc, type);
                    bool ok = placed.Count > 0 && placed.All(i => Worksets.Assign(i, workset));
                    return new LinkActionResult(Compat.IdValue(type.Id), type.Name, ok,
                        ok ? "Placed link(s) on " + workset.Name + "; the type stayed where it was - Revit: " + refused
                           : "Revit refused: " + refused);
                });
        }

        public static List<LinkActionResult> SetPinned(Document doc, IEnumerable<long> typeIds, bool pinned)
        {
            return Edit(doc, pinned ? "AB Link Manager - pin links" : "AB Link Manager - unpin links", Types(doc, typeIds).ToList(), type =>
            {
                List<RevitLinkInstance> placed = Instances(doc, type);
                foreach (RevitLinkInstance instance in placed) instance.Pinned = pinned;
                return new LinkActionResult(Compat.IdValue(type.Id), type.Name, true, placed.Count == 0 ? "Not placed - nothing to pin." : (pinned ? "Pinned." : "Unpinned."));
            });
        }

        public static List<LinkActionResult> SetAttachment(Document doc, IEnumerable<long> typeIds, bool attachment)
        {
            return Edit(doc, "AB Link Manager - " + (attachment ? "attachment" : "overlay"), Types(doc, typeIds).ToList(), type =>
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
                if (result?.LoadResult == LinkLoadResultType.LinkExists) return new LinkActionResult(id, name, false, AlreadyLinkedAs(null));
                return new LinkActionResult(id, name, ok, ok ? "Loaded." : "Revit could not load it: " + (result?.LoadResult.ToString() ?? "no result") + ".");
            }
            catch (Exception ex) { return new LinkActionResult(id, name, false, Explain(type, ex)); }
        }

        /// <summary>
        /// Revit's messages, made actionable where we know better. "The element ... is in a closed workset"
        /// (seen live) becomes which workset to open and where.
        /// </summary>
        private static string Explain(Element element, Exception ex)
        {
            Log.Warn("Link action on " + element.Name + " failed.", ex);
            return Explain(element, Reason(ex));
        }

        /// <summary>
        /// The reason to show for a failure. Revit's own messages are kept; a programming error ("Object
        /// reference not set...") tells the user nothing, so it points to the log, which has the details.
        /// </summary>
        private static string Reason(Exception ex) =>
            ex is NullReferenceException || ex is ArgumentNullException
                ? "Unexpected error - please send the newest log file from " + Log.Folder + "."
                : ex.Message;

        private static string Explain(Element element, string message)
        {
            if (message == null || message.IndexOf("closed workset", StringComparison.OrdinalIgnoreCase) < 0) return message;
            string workset = WorksetName(element);
            return "Its workset" + (workset.Length > 0 ? " \"" + workset + "\"" : string.Empty) +
                   " is closed. Open it in Revit (Collaborate > Worksets) and try again.";
        }

        /// <summary>
        /// A refusal when the link type is on a closed workset - Revit cannot load, reload or unload it there.
        /// Checked BEFORE asking Revit, which otherwise first goes to ACC for the model (slow) and then fails.
        /// </summary>
        private static LinkActionResult OnClosedWorkset(RevitLinkType type)
        {
            Document doc = type.Document;
            if (!doc.IsWorkshared || doc.GetWorksetTable().GetWorkset(type.WorksetId)?.IsOpen != false) return null;
            return new LinkActionResult(Compat.IdValue(type.Id), type.Name, false, Explain(type, "closed workset"));
        }

        private static string WorksetName(Element element)
        {
            try
            {
                Document doc = element.Document;
                return doc.IsWorkshared ? doc.GetWorksetTable().GetWorkset(element.WorksetId)?.Name ?? string.Empty : string.Empty;
            }
            catch { return string.Empty; }
        }

        /// <summary>
        /// Runs <paramref name="edit"/> for each link - one transaction per link, all inside one transaction
        /// group, so the whole action is ONE Undo while a link Revit refuses is rolled back alone. When a link's
        /// edit is refused and a <paramref name="fallback"/> is given, the fallback gets a second try with
        /// Revit's reason. Links another user has borrowed are reported and skipped up front.
        /// </summary>
        private static List<LinkActionResult> Edit(Document doc, string undoName, List<RevitLinkType> types,
                                                   Func<RevitLinkType, LinkActionResult> edit,
                                                   Func<RevitLinkType, string, LinkActionResult> fallback = null,
                                                   Action prepare = null)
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
                // Take ownership up front (outside any transaction, as Revit requires).
                var ids = editable.SelectMany(t => Instances(doc, t).Select(i => i.Id).Concat(new[] { t.Id })).ToList();
                try { WorksharingUtils.CheckoutElements(doc, ids); }
                catch (Exception ex) { Log.Warn("Checkout failed: " + ex.Message); }
            }

            using (var group = new TransactionGroup(doc, undoName))
            {
                group.Start();
                if (prepare != null)
                {
                    Attempt(doc, undoName, () => { prepare(); return null; }, out string notPrepared);
                    if (notPrepared != null)
                    {
                        group.RollBack();
                        results.AddRange(editable.Select(t => new LinkActionResult(Compat.IdValue(t.Id), t.Name, false, notPrepared)));
                        return results;
                    }
                }

                foreach (RevitLinkType type in editable)
                {
                    long id = Compat.IdValue(type.Id);
                    string name = type.Name;
                    LinkActionResult result = Attempt(doc, undoName, () => edit(type), out string refused);
                    if (refused != null && fallback != null)
                    {
                        string firstRefusal = refused;
                        result = Attempt(doc, undoName, () => fallback(type, firstRefusal), out refused);
                    }
                    results.Add(refused != null ? new LinkActionResult(id, name, false, Explain(type, refused)) : result);
                }

                if (results.Any(r => r.Ok)) group.Assimilate();
                else group.RollBack();
            }
            return results;
        }

        /// <summary>One transaction around <paramref name="edit"/>. Null result and a reason when Revit refused.</summary>
        private static LinkActionResult Attempt(Document doc, string name, Func<LinkActionResult> edit, out string refused)
        {
            refused = null;
            using (var t = new Transaction(doc, name))
            {
                t.Start();
                Failures failures = Failures.Attach(t);
                LinkActionResult result;
                try { result = edit(); }
                catch (Exception ex)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    Log.Warn(name + " failed.", ex);
                    refused = Reason(ex);
                    return null;
                }
                if (t.Commit() != TransactionStatus.Committed)
                {
                    refused = failures.Errors.Count > 0 ? string.Join(" ", failures.Errors) : "Revit rolled the change back.";
                    return null;
                }
                return result;
            }
        }

        private static string AlreadyLinkedAs(string otherLink) =>
            "That model is already linked in this model" + (string.IsNullOrEmpty(otherLink) ? "" : " as \"" + otherLink + "\"") +
            ". Revit loads a model only once - remove one of the two links first.";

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
