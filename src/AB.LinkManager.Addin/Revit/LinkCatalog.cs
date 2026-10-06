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

            ModelPath path = null;
            try { path = type.GetExternalFileReference()?.GetPath(); }
            catch (Exception ex) { Log.Warn("Path of " + type.Name + " not read: " + ex.Message); }

            if (path != null && !path.Empty)
            {
                info.Path = ModelPathUtils.ConvertModelPathToUserVisiblePath(path);
                if (path.CloudPath)
                {
                    info.Source = LinkSource.Cloud;
                    info.Region = path.Region ?? string.Empty;
                    info.ProjectGuid = path.GetProjectGUID().ToString();
                    info.ModelGuid = path.GetModelGUID().ToString();
                }
                else
                {
                    info.Source = path.ServerPath ? LinkSource.Server : LinkSource.Local;
                }
            }

            if (doc.IsWorkshared)
            {
                WorksetTable table = doc.GetWorksetTable();
                info.Workset = table.GetWorkset(type.WorksetId)?.Name ?? string.Empty;
                info.InstanceWorksets = string.Join("; ", placed
                    .Select(i => table.GetWorkset(i.WorksetId)?.Name)
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Distinct(WorksetNames.Comparer)
                    .OrderBy(n => n, WorksetNames.Comparer));
            }
            return info;
        }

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
