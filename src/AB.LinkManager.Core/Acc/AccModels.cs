using System;
using System.Collections.Generic;

namespace AB.LinkManager.Core.Acc
{
    // Plain data read from Autodesk Platform Services (APS) Data Management. No UI state lives here:
    // windows wrap these in their own view models, so the same classes serve any tool.

    /// <summary>An ACC / BIM 360 account ("hub").</summary>
    public sealed class AccHub
    {
        public string Id { get; set; }
        public string Name { get; set; }

        /// <summary>APS data region, e.g. "US" or "EMEA".</summary>
        public string Region { get; set; }

        public override string ToString() => Name ?? Id ?? "(hub)";
    }

    public sealed class AccProject
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string HubId { get; set; }
        public string HubName { get; set; }
        public string Region { get; set; }

        public override string ToString() => Name ?? Id ?? "(project)";
    }

    public sealed class AccFolder
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public AccProject Project { get; set; }

        /// <summary>Null for a top folder such as "Project Files".</summary>
        public AccFolder Parent { get; set; }

        /// <summary>"Project Files / Design / Arch" - for display and reports.</summary>
        public string Path => Parent == null ? Name ?? string.Empty : Parent.Path + " / " + (Name ?? string.Empty);

        public override string ToString() => Name ?? Id ?? "(folder)";
    }

    /// <summary>A .rvt file in ACC, as its latest ("tip") version describes it.</summary>
    public sealed class AccModel
    {
        public string ItemId { get; set; }

        /// <summary>The tip version's id (a URN), e.g. "urn:adsk.wipprod:fs.file:vf.abc?version=7".</summary>
        public string VersionId { get; set; }

        public int VersionNumber { get; set; }

        /// <summary>File name with extension, e.g. "PRJ-ZZ-XX-M3-A-0001.rvt".</summary>
        public string Name { get; set; }

        public long SizeBytes { get; set; }
        public DateTime ModifiedUtc { get; set; }
        public string ModifiedBy { get; set; }

        /// <summary>
        /// Revit cloud model identity (attributes.extension.data). Present only for Revit Cloud
        /// Worksharing / cloud models; a .rvt simply uploaded to ACC has neither and cannot be linked
        /// as a cloud model.
        /// </summary>
        public string ProjectGuid { get; set; }
        public string ModelGuid { get; set; }

        /// <summary>The Revit release the model was saved in (e.g. 2024); 0 when ACC does not say.</summary>
        public int RevitVersion { get; set; }

        public AccFolder Folder { get; set; }
        public AccProject Project => Folder?.Project;

        public bool IsCloudModel => Guid.TryParse(ProjectGuid, out _) && Guid.TryParse(ModelGuid, out _);

        /// <summary>
        /// How the cloud model is shared (attributes.extension.data.modelType): "multiuser" for a workshared
        /// cloud model, "singleuser" for a cloud model saved without worksharing. Empty for an uploaded file.
        /// </summary>
        public string ModelType { get; set; }

        /// <summary>
        /// A cloud model several people work in (Revit Cloud Worksharing). Only a clear "singleuser" says
        /// otherwise, so a cloud model ACC does not describe still counts.
        /// </summary>
        public bool IsWorkshared => IsCloudModel && !string.Equals(ModelType, "singleuser", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The item this file was copied from (attributes.extension.data.originalItemUrn); empty or equal
        /// to ItemId for an original.
        /// </summary>
        public string OriginalItemId { get; set; }

        /// <summary>
        /// True for a copy of another file (attributes.extension.data.originalItemUrn is another item).
        /// Informational only - checked live, two kinds behave differently:
        ///   * Design Collaboration "Consumed" packages are copies with their OWN cloud identity: they link
        ///     normally (that is the DC workflow).
        ///   * A file copied into ANOTHER project keeps the source project's identity, so linking it links
        ///     the original there - and if that original is gone or out of reach, Revit spends ~7 minutes per
        ///     model before failing. LinkSession flags those (ProjectGuid differs from the project's own).
        /// </summary>
        public bool IsCopy => !string.IsNullOrEmpty(OriginalItemId) && !string.Equals(OriginalItemId, ItemId, StringComparison.Ordinal);

        /// <summary>The name without ".rvt" - what Revit calls the link.</summary>
        public string Title => ModelNames.Normalize(Name);

        public override string ToString() => Name ?? ItemId ?? "(model)";
    }

    /// <summary>One page-merged listing of a folder.</summary>
    public sealed class AccFolderContents
    {
        public List<AccFolder> Folders { get; } = new List<AccFolder>();

        /// <summary>Every .rvt in the folder, cloud model or not (check IsCloudModel).</summary>
        public List<AccModel> Models { get; } = new List<AccModel>();
    }

    /// <summary>Progress of a folder-tree walk: one more folder read, and the models it held.</summary>
    public sealed class FolderScan
    {
        public FolderScan(int foldersRead, int modelsFound, IReadOnlyList<AccModel> newModels)
        {
            FoldersRead = foldersRead;
            ModelsFound = modelsFound;
            NewModels = newModels;
        }

        public int FoldersRead { get; }
        public int ModelsFound { get; }
        public IReadOnlyList<AccModel> NewModels { get; }
    }

    /// <summary>A version of an item, as the versions endpoint reports it.</summary>
    public sealed class AccVersion
    {
        public string Id { get; set; }
        public string ItemId { get; set; }
        public int VersionNumber { get; set; }
        public DateTime ModifiedUtc { get; set; }
    }

    /// <summary>A readable failure talking to ACC - shown to the user as is.</summary>
    public sealed class AccException : Exception
    {
        public AccException(string message, int statusCode = 0, Exception inner = null) : base(message, inner)
        {
            StatusCode = statusCode;
        }

        /// <summary>HTTP status, or 0 when the request never got an answer.</summary>
        public int StatusCode { get; }
    }
}
