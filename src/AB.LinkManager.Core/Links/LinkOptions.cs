namespace AB.LinkManager.Core
{
    /// <summary>Where a new link is placed - the four automatic placements of Revit's own Link dialog.</summary>
    public enum LinkPlacement
    {
        /// <summary>Internal origin to internal origin (Revit: ImportPlacement.Origin).</summary>
        InternalOrigin = 0,
        /// <summary>Center to center (ImportPlacement.Centered).</summary>
        Center = 1,
        /// <summary>By shared coordinates (ImportPlacement.Shared).</summary>
        SharedCoordinates = 2,
        /// <summary>Project base point to project base point (ImportPlacement.Site).</summary>
        ProjectBasePoint = 3
    }

    /// <summary>Which workset a new link goes on.</summary>
    public enum WorksetMode
    {
        /// <summary>Whatever workset is active in Revit.</summary>
        Active = 0,
        /// <summary>One named workset for every link (created if missing).</summary>
        Named = 1,
        /// <summary>A workset per link, named by a WorksetPattern (created if missing).</summary>
        Pattern = 2
    }

    /// <summary>Everything about HOW models are linked - shared by a batch, a preset and the settings file.</summary>
    public sealed class LinkOptions
    {
        public LinkPlacement Placement { get; set; } = LinkPlacement.InternalOrigin;

        /// <summary>True for Attachment, false for Overlay (Revit's default for new links).</summary>
        public bool Attachment { get; set; }

        /// <summary>Pin the placed link so it cannot be moved by accident.</summary>
        public bool Pin { get; set; } = true;

        public WorksetMode WorksetMode { get; set; } = WorksetMode.Pattern;

        /// <summary>The workset for WorksetMode.Named.</summary>
        public string WorksetName { get; set; } = string.Empty;

        /// <summary>The pattern for WorksetMode.Pattern.</summary>
        public string WorksetPattern { get; set; } = Core.WorksetPattern.Default;

        public LinkOptions Clone() => (LinkOptions)MemberwiseClone();

        public static string Describe(LinkPlacement placement)
        {
            switch (placement)
            {
                case LinkPlacement.Center: return "Auto - Center to Center";
                case LinkPlacement.SharedCoordinates: return "Auto - By Shared Coordinates";
                case LinkPlacement.ProjectBasePoint: return "Auto - Project Base Point to Project Base Point";
                default: return "Auto - Internal Origin to Internal Origin";
            }
        }
    }
}
