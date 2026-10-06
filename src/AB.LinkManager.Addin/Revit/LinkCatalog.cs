using System;
using System.Collections.Generic;
using System.Linq;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Core;
using Autodesk.Revit.DB;

namespace AB.LinkManager.Addin.Revit
{
    /// <summary>Reads every top-level Revit link in a model into plain LinkInfo records. Read-only.</summary>
    internal static class LinkCatalog
    {
        public static List<LinkInfo> Read(Document doc)
        {
            Dictionary<ElementId, List<RevitLinkInstance>> instances = new FilteredElementCollector(doc)
                .OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>()
                .GroupBy(i => i.GetTypeId())
                .ToDictionary(g => g.Key, g => g.ToList());

            var links = new List<LinkInfo>();
            foreach (RevitLinkType type in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkType)).Cast<RevitLinkType>())
            {
                // Nested links come with their parent link and cannot be managed on their own.
                if (type.IsNestedLink) continue;
                try
                {
                    links.Add(Describe(doc, type, instances.TryGetValue(type.Id, out var placed) ? placed : new List<RevitLinkInstance>()));
                }
                catch (Exception ex)
                {
                    Log.Error("Link " + type.Name + " not read.", ex);
                    links.Add(new LinkInfo { TypeId = Compat.IdValue(type.Id), Name = type.Name, State = LinkState.Other });
                }
            }
            return links.OrderBy(l => l.Name, ModelNames.Comparer).ToList();
        }

        private static LinkInfo Describe(Document doc, RevitLinkType type, List<RevitLinkInstance> placed)
        {
            var info = new LinkInfo
            {
                TypeId = Compat.IdValue(type.Id),
                Name = type.Name,
                State = StateOf(type),
                Attachment = type.AttachmentType == AttachmentType.Attachment,
                InstanceCount = placed.Count,
                PinnedCount = placed.Count(i => i.Pinned)
            };

            if (type.IsExternalFileReference()) ReadFilePath(type, info);
            else ReadCloudIdentity(type, info);

            if (doc.IsWorkshared)
            {
                WorksetTable table = doc.GetWorksetTable();
                info.Workset = table.GetWorkset(type.WorksetId)?.Name ?? string.Empty;
                // Revit reports such a link as plain "Unloaded"; say why - nothing can be done to it until the workset is open.
                if (table.GetWorkset(type.WorksetId)?.IsOpen == false) info.State = LinkState.InClosedWorkset;
                info.InstanceWorksets = string.Join("; ", placed
                    .Select(i => table.GetWorkset(i.WorksetId)?.Name)
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Distinct(WorksetNames.Comparer)
                    .OrderBy(n => n, WorksetNames.Comparer));
            }
            return info;
        }

        /// <summary>Local and Revit Server links: an ordinary external file reference.</summary>
        private static void ReadFilePath(RevitLinkType type, LinkInfo info)
        {
            ModelPath path = null;
            try { path = type.GetExternalFileReference()?.GetPath(); }
            catch (Exception ex) { Log.Warn("Path of " + type.Name + " not read: " + ex.Message); }
            if (path == null || path.Empty) return;

            info.Path = ModelPathUtils.ConvertModelPathToUserVisiblePath(path);
            info.Source = path.ServerPath ? LinkSource.Server : LinkSource.Local;
        }

        /// <summary>
        /// Cloud (ACC) links are NOT external file references - GetExternalFileReference throws "This Element
        /// does not represent an external file". Their identity is in the external resource reference
        /// (checked live, Revit 2026.5): InSessionPath "Autodesk Docs://Project/Folder/Model.rvt" and the
        /// reference information LinkedModelProjectId, LinkedModelModelId, LinkedModelRegion,
        /// ForgeDmProjectId and ForgeDmItemUrn.
        /// </summary>
        private static void ReadCloudIdentity(RevitLinkType type, LinkInfo info)
        {
            try
            {
                foreach (KeyValuePair<ExternalResourceType, ExternalResourceReference> pair in type.GetExternalResourceReferences())
                {
                    IDictionary<string, string> data = pair.Value.GetReferenceInformation();
                    if (!data.TryGetValue("LinkedModelModelId", out string modelGuid)) continue;

                    info.Source = LinkSource.Cloud;
                    info.ModelGuid = modelGuid;
                    info.ProjectGuid = Value(data, "LinkedModelProjectId");
                    info.Region = Value(data, "LinkedModelRegion");
                    info.AccProjectId = Value(data, "ForgeDmProjectId");
                    info.AccItemId = Value(data, "ForgeDmItemUrn");
                    // Revit gives no path for a cloud link that is not loaded in this session (e.g. on a closed workset).
                    info.Path = string.IsNullOrEmpty(pair.Value.InSessionPath)
                        ? "Autodesk Docs (path shown once the link is loaded)"
                        : pair.Value.InSessionPath;
                    return;
                }
            }
            catch (Exception ex) { Log.Warn("Cloud identity of " + type.Name + " not read: " + ex.Message); }
        }

        private static string Value(IDictionary<string, string> data, string key) =>
            data.TryGetValue(key, out string value) ? value ?? string.Empty : string.Empty;

        private static LinkState StateOf(RevitLinkType type)
        {
            switch (type.GetLinkedFileStatus())
            {
                case LinkedFileStatus.Loaded: return LinkState.Loaded;
                case LinkedFileStatus.Unloaded: return LinkState.Unloaded;
                case LinkedFileStatus.LocallyUnloaded: return LinkState.UnloadedForMe;
                case LinkedFileStatus.NotFound: return LinkState.NotFound;
                case LinkedFileStatus.InClosedWorkset: return LinkState.InClosedWorkset;
                default: return LinkState.Other;
            }
        }
    }
}
