using System;
using System.Collections.Generic;
using System.Linq;
using AB.LinkManager.Addin.Infrastructure;
using AB.LinkManager.Core;
using Autodesk.Revit.DB;

namespace AB.LinkManager.Addin.Revit
{
    /// <summary>What the window needs to know about the model links go INTO. Read once per refresh.</summary>
    internal sealed class HostModel
    {
        public string Title { get; private set; } = string.Empty;

        /// <summary>The running Revit release, e.g. 2026.</summary>
        public int RevitVersion { get; private set; }
        public bool IsWorkshared { get; private set; }
        public bool IsCloud { get; private set; }

        /// <summary>Cloud region of the host itself ("US", "EMEA", ...); empty for a local or server model.</summary>
        public string CloudRegion { get; private set; } = string.Empty;

        /// <summary>Revit cloud project GUID of the host - the identity every original model in its ACC project shares.</summary>
        public string CloudProjectGuid { get; private set; } = string.Empty;

        /// <summary>Revit cloud model GUID of the host itself - so the host is never offered as its own link.</summary>
        public string CloudModelGuid { get; private set; } = string.Empty;

        /// <summary>ACC project of the host, from its cloud path; null for a local or server model.</summary>
        public string CloudProjectName { get; private set; }

        /// <summary>
        /// Revit links ACC models only into a model that is itself on ACC: RevitLinkType.Create refuses a
        /// local host with "This Document is a not cloud model" (checked live, Revit 2026.5).
        /// </summary>
        public bool CanLinkFromAcc => IsCloud;

        public const string NeedsCloudHost =
            "Revit links ACC models only into a model that is itself on ACC. Open the host model from ACC (Autodesk Docs) to link ACC models into it.";

        /// <summary>User worksets, sorted. Empty when the model is not workshared.</summary>
        public List<string> Worksets { get; private set; } = new List<string>();

        public string ActiveWorkset { get; private set; } = string.Empty;

        public static HostModel Read(Document doc)
        {
            var host = new HostModel
            {
                Title = doc.Title,
                RevitVersion = int.TryParse(doc.Application.VersionNumber, out int year) ? year : 0,
                IsWorkshared = doc.IsWorkshared,
                CloudProjectName = ModelNames.CloudProjectName(doc.PathName)
            };

            try
            {
                if (doc.IsModelInCloud)
                {
                    host.IsCloud = true;
                    ModelPath cloud = doc.GetCloudModelPath();
                    host.CloudRegion = cloud?.Region ?? string.Empty;
                    host.CloudProjectGuid = cloud?.GetProjectGUID().ToString() ?? string.Empty;
                    host.CloudModelGuid = cloud?.GetModelGUID().ToString() ?? string.Empty;
                }
            }
            catch (Exception ex) { Log.Warn("Cloud path of the host not read: " + ex.Message); }

            if (doc.IsWorkshared)
            {
                host.Worksets = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset)
                    .Select(w => w.Name).OrderBy(n => n, WorksetNames.Comparer).ToList();
                WorksetTable table = doc.GetWorksetTable();
                host.ActiveWorkset = table.GetWorkset(table.GetActiveWorksetId())?.Name ?? string.Empty;
            }
            return host;
        }

        /// <summary>
        /// The cloud region to build a link's cloud path with. The host's own region wins when the host
        /// is a cloud model - a cloud model can only link models from its own region anyway. Otherwise
        /// the region of the model's ACC hub is used as APS reports it ("US", "EMEA", ...), which is the
        /// same naming Revit uses (ACC's newer regions included - see ModelPathUtils.GetAllCloudRegions,
        /// Revit 2026.3+). "US" when nothing is known.
        /// </summary>
        public string RegionFor(string accHubRegion)
        {
            if (!string.IsNullOrEmpty(CloudRegion)) return CloudRegion;
            return string.IsNullOrWhiteSpace(accHubRegion) ? "US" : accHubRegion.Trim().ToUpperInvariant();
        }
    }
}
