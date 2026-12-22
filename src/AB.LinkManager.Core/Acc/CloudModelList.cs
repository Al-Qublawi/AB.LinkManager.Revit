using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AB.LinkManager.Core.Acc
{
    /// <summary>Why a .rvt found in ACC is, or is not, in the model list.</summary>
    public enum ModelListStatus
    {
        Listed,
        UploadedFile,
        NotWorkshared,
        Copy,
        ConsumedFolder,
        Duplicate
    }

    /// <summary>One .rvt of the project with the decision taken for it.</summary>
    public sealed class ModelListEntry
    {
        public ModelListEntry(AccModel model, ModelListStatus status)
        {
            Model = model;
            Status = status;
        }

        public AccModel Model { get; }
        public ModelListStatus Status { get; }

        public string StatusText
        {
            get
            {
                switch (Status)
                {
                    case ModelListStatus.Listed: return "Listed";
                    case ModelListStatus.UploadedFile: return "Skipped - uploaded file, not a cloud model";
                    case ModelListStatus.NotWorkshared: return "Skipped - cloud model without worksharing";
                    case ModelListStatus.Copy: return "Skipped - copy of another model";
                    case ModelListStatus.ConsumedFolder: return "Skipped - in a Consumed folder";
                    default: return "Skipped - same model already listed";
                }
            }
        }
    }

    /// <summary>
    /// The list of a project's workshared cloud models that batch tools read to open them without
    /// browsing - the text format of Bird Tools (DynamoMultiplayer, Navis Exporter), one model per line:
    ///
    ///     file:,Autodesk Docs://Project/Model.rvt,BIM 360 Model,projectGuid,modelGuid,,US
    ///
    /// The path has no folders: project and file name only, exactly as Revit names an open cloud model.
    ///
    /// Listed are the ORIGINAL workshared cloud models. Left out, each with its reason in the details file:
    /// uploaded .rvt files (no cloud identity), cloud models saved without worksharing, copies (Design
    /// Collaboration "Consumed" / "Shared" packages, files copied between projects), anything inside a
    /// folder named "Consumed" (the owner's rule: a model saved there is not a working model even when it
    /// is an original) and a second file with the identity of one already listed.
    ///
    /// Those rules are for a whole project or folder (Decide). Models ticked one by one are listed as ticked
    /// (Ticked).
    /// </summary>
    public static class CloudModelList
    {
        public const string ModelKind = "BIM 360 Model";
        public const string DefaultRegion = "US";
        public const string ConsumedFolderName = "Consumed";

        /// <summary>
        /// The folders to read for "the whole project": "Project Files" when the user can see it, otherwise
        /// every top folder (with partial permissions ACC shows the highest folders the user may open).
        /// </summary>
        public static List<AccFolder> WholeProjectRoots(IEnumerable<AccFolder> topFolders)
        {
            List<AccFolder> all = (topFolders ?? Enumerable.Empty<AccFolder>()).Where(f => f != null).ToList();
            List<AccFolder> projectFiles = all.Where(f => string.Equals(f.Name, "Project Files", StringComparison.OrdinalIgnoreCase)).ToList();
            return projectFiles.Count > 0 ? projectFiles : all;
        }

        /// <summary>Every model with its decision, sorted by folder and name.</summary>
        public static List<ModelListEntry> Decide(IEnumerable<AccModel> models)
        {
            var entries = new List<ModelListEntry>();
            var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AccModel model in (models ?? Enumerable.Empty<AccModel>())
                         .OrderBy(m => m.Folder?.Path, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            {
                ModelListStatus status =
                    !model.IsCloudModel ? ModelListStatus.UploadedFile
                    : !model.IsWorkshared ? ModelListStatus.NotWorkshared
                    : model.IsCopy ? ModelListStatus.Copy
                    : IsInConsumedFolder(model) ? ModelListStatus.ConsumedFolder
                    : !listed.Add(model.ModelGuid.Trim()) ? ModelListStatus.Duplicate
                    : ModelListStatus.Listed;
                entries.Add(new ModelListEntry(model, status));
            }
            return entries;
        }

        /// <summary>
        /// The entries for models the user ticked by hand: every one that has GUIDs is listed, also copies,
        /// models in a Consumed folder and models without worksharing - the tick is the decision, so the
        /// rules of Decide do not apply. Only uploaded files stay out: they have no GUIDs to write.
        /// </summary>
        public static List<ModelListEntry> Ticked(IEnumerable<AccModel> models)
        {
            return (models ?? Enumerable.Empty<AccModel>())
                .OrderBy(m => m.Folder?.Path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(m => new ModelListEntry(m, m.IsCloudModel ? ModelListStatus.Listed : ModelListStatus.UploadedFile))
                .ToList();
        }

        /// <summary>Why a model cannot be ticked for the list; null when it can.</summary>
        public static string WhyNotTickable(AccModel model) =>
            model.IsCloudModel ? null : "Uploaded file - it has no GUIDs in ACC";

        /// <summary>What a tickable model is when it is not an ordinary working model; empty when it is one.</summary>
        public static string NoteFor(AccModel model) =>
            model.IsCopy ? "Copy of another model"
            : IsInConsumedFolder(model) ? "In a Consumed folder"
            : model.IsCloudModel && !model.IsWorkshared ? "Cloud model without worksharing"
            : string.Empty;

        /// <summary>True when the model's folder, or any folder above it, is named "Consumed".</summary>
        public static bool IsInConsumedFolder(AccModel model)
        {
            for (AccFolder folder = model.Folder; folder != null; folder = folder.Parent)
                if (string.Equals((folder.Name ?? string.Empty).Trim(), ConsumedFolderName, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>The line of one cloud model.</summary>
        public static string Line(AccModel model)
        {
            string region = string.IsNullOrWhiteSpace(model.Project?.Region) ? DefaultRegion : model.Project.Region.Trim();
            return string.Join(",",
                "file:",
                "Autodesk Docs://" + (model.Project?.Name ?? string.Empty) + "/" + model.Name,
                ModelKind,
                (model.ProjectGuid ?? string.Empty).Trim().ToLowerInvariant(),
                (model.ModelGuid ?? string.Empty).Trim().ToLowerInvariant(),
                string.Empty,
                region);
        }

        /// <summary>The lines of the listed models, sorted by file name.</summary>
        public static List<string> Lines(IEnumerable<ModelListEntry> entries)
        {
            return entries.Where(e => e.Status == ModelListStatus.Listed)
                .OrderBy(e => e.Model.Name, StringComparer.OrdinalIgnoreCase)
                .Select(e => Line(e.Model))
                .ToList();
        }

        /// <summary>Writes the list (UTF-8 with BOM, one line per listed model). Returns how many were written.</summary>
        public static int Write(string path, IEnumerable<ModelListEntry> entries)
        {
            List<string> lines = Lines(entries);
            var sb = new StringBuilder();
            foreach (string line in lines) sb.Append(line).Append("\r\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
            return lines.Count;
        }

        /// <summary>"C:\x\Project_rvt_list.txt" -> "C:\x\Project_rvt_list_details.csv".</summary>
        public static string DetailsPathFor(string listPath) =>
            Path.Combine(Path.GetDirectoryName(listPath) ?? string.Empty, Path.GetFileNameWithoutExtension(listPath) + "_details.csv");

        /// <summary>Every .rvt that was found, with its folder and why it was listed or skipped - for checking the list.</summary>
        public static void WriteDetails(string path, IEnumerable<ModelListEntry> entries)
        {
            Csv.Write(path,
                new[] { "Status", "Folder", "File", "Model type", "Version", "Revit", "Project GUID", "Model GUID" },
                entries.Select(e => new[]
                {
                    e.StatusText,
                    e.Model.Folder?.Path ?? string.Empty,
                    e.Model.Name,
                    e.Model.ModelType ?? string.Empty,
                    e.Model.VersionNumber > 0 ? "v" + e.Model.VersionNumber : string.Empty,
                    e.Model.RevitVersion > 0 ? "R" + e.Model.RevitVersion : string.Empty,
                    e.Model.ProjectGuid ?? string.Empty,
                    e.Model.ModelGuid ?? string.Empty
                }));
        }

        /// <summary>"312 listed · skipped: 4,810 copies, 12 uploaded files" - for a status line.</summary>
        public static string Summary(IReadOnlyCollection<ModelListEntry> entries)
        {
            int Count(ModelListStatus s) => entries.Count(e => e.Status == s);
            var skipped = new List<string>();
            if (Count(ModelListStatus.Copy) > 0) skipped.Add(Count(ModelListStatus.Copy) + " copies");
            if (Count(ModelListStatus.ConsumedFolder) > 0) skipped.Add(Count(ModelListStatus.ConsumedFolder) + " in Consumed folders");
            if (Count(ModelListStatus.NotWorkshared) > 0) skipped.Add(Count(ModelListStatus.NotWorkshared) + " without worksharing");
            if (Count(ModelListStatus.UploadedFile) > 0) skipped.Add(Count(ModelListStatus.UploadedFile) + " uploaded files");
            if (Count(ModelListStatus.Duplicate) > 0) skipped.Add(Count(ModelListStatus.Duplicate) + " repeated");
            return Count(ModelListStatus.Listed) + " workshared cloud model(s) listed out of " + entries.Count + " .rvt file(s)" +
                   (skipped.Count > 0 ? " - skipped: " + string.Join(", ", skipped) : string.Empty);
        }

        /// <summary>
        /// A file name for a list of ticked models: "My Project_ticked_rvt_list.txt" - never the name of the
        /// whole project's list, so one does not replace the other. Ticks can span projects.
        /// </summary>
        public static string FileNameForTicked(IEnumerable<AccModel> models)
        {
            List<string> projects = models.Select(m => m.Project?.Name ?? "Project").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return FileNameFor((projects.Count == 1 ? projects[0] : "Several projects") + "_ticked");
        }

        /// <summary>A file name for the project's list: "My Project_rvt_list.txt".</summary>
        public static string FileNameFor(string projectName)
        {
            string safe = new string((projectName ?? "Project").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
            return (safe.Length == 0 ? "Project" : safe) + "_rvt_list.txt";
        }
    }
}
