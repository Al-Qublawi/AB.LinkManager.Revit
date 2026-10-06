using System;
using System.Collections.Generic;
using System.Linq;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Core;
using Autodesk.Revit.DB;

namespace AB.LinkManager.Addin.Revit
{
    /// <summary>
    /// Links ACC cloud models into a host model.
    ///
    /// A cloud model is addressed by region + project GUID + model GUID; ModelPathUtils turns those into
    /// a cloud ModelPath and RevitLinkType.Create links it. The whole batch is ONE Undo step (a
    /// TransactionGroup), but each model has its own transaction inside it, so a model that fails is
    /// rolled back alone and the others are kept.
    ///
    /// Must run in Revit's API context (see RevitTask). Originally by Zhequan Zhang (BIM Link Manager).
    /// </summary>
    internal static class LinkCreator
    {
        /// <param name="onProgress">Called before and after each model - the window repaints its row.</param>
        /// <param name="stopRequested">Checked between models; the model in progress always finishes.</param>
        public static void Link(Document doc, HostModel host, IList<LinkRequest> requests, LinkOptions options,
                                Action<LinkRequest> onProgress, Func<bool> stopRequested)
        {
            if (requests.Count == 0) return;
            if (!host.CanLinkFromAcc)
            {
                foreach (LinkRequest r in requests) Finish(r, LinkOutcome.Failed, HostModel.NeedsCloudHost);
                return;
            }

            List<LinkInfo> existing = LinkCatalog.Read(doc);
            WorksetTable worksetTable = doc.IsWorkshared ? doc.GetWorksetTable() : null;
            WorksetId originalActive = worksetTable?.GetActiveWorksetId();

            using (var group = new TransactionGroup(doc, "AB Link Manager - link " + requests.Count + (requests.Count == 1 ? " model" : " models")))
            {
                group.Start();
                try
                {
                    CreateWorksets(doc, requests);

                    foreach (LinkRequest request in requests)
                    {
                        if (stopRequested())
                        {
                            Finish(request, LinkOutcome.Cancelled, "Stopped before this model.");
                            onProgress(request);
                            continue;
                        }

                        request.Outcome = LinkOutcome.Running;
                        onProgress(request);
                        LinkOne(doc, host, request, options, existing, worksetTable);
                        onProgress(request);
                    }
                }
                finally
                {
                    // The active workset is put back even if a model failed half way.
                    if (worksetTable != null && originalActive != null)
                    {
                        try { worksetTable.SetActiveWorksetId(originalActive); }
                        catch (Exception ex) { Log.Warn("Active workset not restored: " + ex.Message); }
                    }

                    if (requests.Any(r => r.Outcome == LinkOutcome.Linked)) group.Assimilate();
                    else group.RollBack();
                }
            }
        }

        private static void CreateWorksets(Document doc, IList<LinkRequest> requests)
        {
            if (!doc.IsWorkshared) return;
            var names = requests.Select(r => r.Workset).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            if (names.All(n => Worksets.Find(doc, n) != null)) return;

            using (var t = new Transaction(doc, "Create link worksets"))
            {
                t.Start();
                Failures.Attach(t);
                List<string> created = Worksets.CreateMissing(doc, names);
                t.Commit();
                if (created.Count > 0) Log.Info("Created worksets: " + string.Join(", ", created));
            }
        }

        private static void LinkOne(Document doc, HostModel host, LinkRequest request, LinkOptions options,
                                    List<LinkInfo> existing, WorksetTable worksetTable)
        {
            if (!Guid.TryParse(request.ProjectGuid, out Guid projectGuid) || !Guid.TryParse(request.ModelGuid, out Guid modelGuid))
            {
                Finish(request, LinkOutcome.Skipped, "Not a Revit cloud model (no cloud GUIDs) - it cannot be linked from ACC.");
                return;
            }

            if (string.Equals(request.ModelGuid, host.CloudModelGuid, StringComparison.OrdinalIgnoreCase))
            {
                Finish(request, LinkOutcome.Skipped, "This is the model you have open - a model cannot be linked into itself.");
                return;
            }

            LinkInfo already = existing.FirstOrDefault(l => l.IsCloudModel(request.ProjectGuid, request.ModelGuid));
            if (already != null)
            {
                Finish(request, LinkOutcome.Skipped, "Already linked as \"" + already.Name + "\".");
                return;
            }

            string region = host.RegionFor(request.Region);
            ModelPath cloudPath;
            try { cloudPath = ModelPathUtils.ConvertCloudGUIDsToCloudPath(region, projectGuid, modelGuid); }
            catch (Exception ex)
            {
                Finish(request, LinkOutcome.Failed, ExplainCloudPathFailure(ex, region));
                return;
            }

            // New elements land on the ACTIVE workset, so the target workset is made active for this model.
            if (worksetTable != null && !string.IsNullOrWhiteSpace(request.Workset))
            {
                Workset target = Worksets.Find(doc, request.Workset);
                if (target == null)
                {
                    Finish(request, LinkOutcome.Failed, "Workset \"" + request.Workset + "\" could not be created.");
                    return;
                }
                worksetTable.SetActiveWorksetId(target.Id);
            }

            using (var t = new Transaction(doc, "Link " + request.Name))
            {
                Failures failures = null;
                try
                {
                    t.Start();
                    failures = Failures.Attach(t);

                    LinkLoadResult load = RevitLinkType.Create(doc, cloudPath, new RevitLinkOptions(false));
                    if (load == null || load.ElementId == ElementId.InvalidElementId || load.LoadResult != LinkLoadResultType.LinkLoaded)
                    {
                        t.RollBack();
                        Finish(request, LinkOutcome.Failed, "Revit could not load the model: " + (load?.LoadResult.ToString() ?? "no result") + ".");
                        return;
                    }

                    var type = (RevitLinkType)doc.GetElement(load.ElementId);
                    type.AttachmentType = options.Attachment ? AttachmentType.Attachment : AttachmentType.Overlay;

                    RevitLinkInstance instance = RevitLinkInstance.Create(doc, load.ElementId, Placement(options.Placement));
                    if (options.Pin) instance.Pinned = true;

                    TransactionStatus status = t.Commit();
                    request.Warnings.AddRange(failures.Warnings);
                    if (status != TransactionStatus.Committed)
                    {
                        Finish(request, LinkOutcome.Failed, failures.Errors.Count > 0 ? string.Join(" ", failures.Errors) : "Revit did not accept the link (" + status + ").");
                        return;
                    }
                    Finish(request, LinkOutcome.Linked, request.Warnings.Count > 0 ? "Linked, with " + request.Warnings.Count + " warning(s)." : "Linked.");
                    existing.Add(new LinkInfo { Name = type.Name, Source = LinkSource.Cloud, ProjectGuid = request.ProjectGuid, ModelGuid = request.ModelGuid });
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException ex) when (ex.Message.IndexOf("already contains a linked model", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    Finish(request, LinkOutcome.Skipped, "Already linked in this model.");
                }
                catch (Exception ex)
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    Log.Error("Linking " + request.Name + " failed.", ex);
                    Finish(request, LinkOutcome.Failed, ex.Message);
                }
            }
        }

        /// <summary>
        /// ConvertCloudGUIDsToCloudPath asks ACC for the model. "The central model is missing" means no cloud
        /// model has these GUIDs any more - typically a COPY whose original was deleted or moved out of reach.
        /// </summary>
        public static string ExplainCloudPathFailure(Exception ex, string region)
        {
            if (ex.Message.IndexOf("central model is missing", StringComparison.OrdinalIgnoreCase) >= 0)
                return "ACC has no cloud model with this identity any more. If the file is a copy, its original was deleted, moved, or you cannot access it.";
            return "Revit could not find the model on ACC (region " + region + "): " + ex.Message;
        }

        public static ImportPlacement Placement(LinkPlacement placement)
        {
            switch (placement)
            {
                case LinkPlacement.Center: return ImportPlacement.Centered;
                case LinkPlacement.SharedCoordinates: return ImportPlacement.Shared;
                case LinkPlacement.ProjectBasePoint: return ImportPlacement.Site;
                default: return ImportPlacement.Origin;
            }
        }

        private static void Finish(LinkRequest request, LinkOutcome outcome, string message)
        {
            request.Outcome = outcome;
            request.Message = message;
            Log.Info(outcome + ": " + request.Name + " - " + message);
        }
    }
}
