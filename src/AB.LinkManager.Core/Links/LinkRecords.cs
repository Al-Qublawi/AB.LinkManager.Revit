using System;
using System.Collections.Generic;

namespace AB.LinkManager.Core
{
    // Plain records passed between the Revit layer and the window. They hold no Revit objects, so a
    // window can keep them after the Revit call that produced them has finished.

    /// <summary>Where a link's file lives.</summary>
    public enum LinkSource { Cloud, Local, Server }

    /// <summary>A link's state, simplified from Revit's LinkedFileStatus.</summary>
    public enum LinkState { Loaded, Unloaded, UnloadedForMe, NotFound, InClosedWorkset, Other }

    /// <summary>One Revit link (a top-level RevitLinkType and its placed instances).</summary>
    public sealed class LinkInfo
    {
        /// <summary>ElementId value of the RevitLinkType.</summary>
        public long TypeId { get; set; }

        public string Name { get; set; } = string.Empty;
        public LinkState State { get; set; }
        public LinkSource Source { get; set; }

        /// <summary>The path as Revit shows it, e.g. "Autodesk Docs://Tower/Arch.rvt" or "C:\Models\Arch.rvt".</summary>
        public string Path { get; set; } = string.Empty;

        // Cloud identity - set for Source == Cloud.
        public string Region { get; set; } = string.Empty;
        public string ProjectGuid { get; set; } = string.Empty;
        public string ModelGuid { get; set; } = string.Empty;

        /// <summary>APS ids of the linked file (cloud links only): its ACC project and item.</summary>
        public string AccProjectId { get; set; } = string.Empty;
        public string AccItemId { get; set; } = string.Empty;

        /// <summary>Workset of the link type (Revit keeps instances on their own worksets; see InstanceWorksets).</summary>
        public string Workset { get; set; } = string.Empty;

        /// <summary>Distinct worksets of the placed instances, "; "-joined.</summary>
        public string InstanceWorksets { get; set; } = string.Empty;

        public int InstanceCount { get; set; }
        public int PinnedCount { get; set; }
        public bool Attachment { get; set; }

        public string CloudProjectName => ModelNames.CloudProjectName(Path);

        public string StateText
        {
            get
            {
                switch (State)
                {
                    case LinkState.Loaded: return "Loaded";
                    case LinkState.Unloaded: return "Unloaded";
                    case LinkState.UnloadedForMe: return "Unloaded for me";
                    case LinkState.NotFound: return "Not found";
                    case LinkState.InClosedWorkset: return "In a closed workset";
                    default: return "Other";
                }
            }
        }

        public string PinnedText =>
            InstanceCount == 0 ? "-" : PinnedCount == InstanceCount ? "Yes" : PinnedCount == 0 ? "No" : PinnedCount + " of " + InstanceCount;

        /// <summary>Same cloud model (by GUID), regardless of name or path.</summary>
        public bool IsCloudModel(string projectGuid, string modelGuid) =>
            Source == LinkSource.Cloud
            && Guid.TryParse(ModelGuid, out Guid mine) && Guid.TryParse(modelGuid, out Guid theirs) && mine == theirs
            && (string.IsNullOrEmpty(projectGuid) || !Guid.TryParse(ProjectGuid, out Guid p) || !Guid.TryParse(projectGuid, out Guid q) || p == q);
    }

    /// <summary>One model to link, and - after the run - what happened.</summary>
    public sealed class LinkRequest
    {
        public string Name { get; set; } = string.Empty;
        public string FolderPath { get; set; } = string.Empty;
        public string ProjectName { get; set; } = string.Empty;
        public string Region { get; set; } = string.Empty;
        public string ProjectGuid { get; set; } = string.Empty;
        public string ModelGuid { get; set; } = string.Empty;

        /// <summary>Resolved workset name; empty means the active workset.</summary>
        public string Workset { get; set; } = string.Empty;

        public LinkOutcome Outcome { get; set; } = LinkOutcome.Pending;
        public string Message { get; set; } = string.Empty;
        public List<string> Warnings { get; } = new List<string>();
    }

    public enum LinkOutcome { Pending, Running, Linked, Skipped, Failed, Cancelled }

    /// <summary>Result of an action on one existing link (reload, unload, set workset, ...).</summary>
    public sealed class LinkActionResult
    {
        /// <param name="typeId">ElementId value of the RevitLinkType; -1 for a result about the whole action.</param>
        public LinkActionResult(long typeId, string linkName, bool ok, string message)
        {
            TypeId = typeId;
            LinkName = linkName;
            Ok = ok;
            Message = message ?? string.Empty;
        }

        public long TypeId { get; }
        public string LinkName { get; }
        public bool Ok { get; }
        public string Message { get; }

        public override string ToString() => (Ok ? "OK  " : "FAILED  ") + LinkName + (Message.Length > 0 ? " - " + Message : string.Empty);
    }
}
