using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AB.LinkManager.Core
{
    /// <summary>
    /// A saved set of ACC models plus how to link them - e.g. "the 12 discipline models every building
    /// model links". Stored as readable JSON (*.ablinks), so a team can keep presets in a shared folder
    /// and review them in any text editor.
    ///
    /// A preset holds each model's cloud identity (region + project GUID + model GUID), which is all
    /// Revit needs to link it - applying a preset does not have to browse ACC at all.
    /// </summary>
    public sealed class LinkPreset
    {
        public const string FileExtension = ".ablinks";
        public const int FormatVersion = 1;

        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public DateTime SavedUtc { get; set; }
        public string SavedBy { get; set; } = string.Empty;
        public LinkOptions Options { get; set; } = new LinkOptions();
        public List<PresetModel> Models { get; } = new List<PresetModel>();

        // ------------------------------------------------------------------ file

        public static LinkPreset Load(string path)
        {
            LinkPreset preset = FromJson(File.ReadAllText(path, Encoding.UTF8));
            if (string.IsNullOrWhiteSpace(preset.Name)) preset.Name = Path.GetFileNameWithoutExtension(path);
            return preset;
        }

        public void Save(string path)
        {
            File.WriteAllText(path, ToJson(), new UTF8Encoding(false));
        }

        public string ToJson()
        {
            var root = new Dictionary<string, object>
            {
                ["format"] = "AB Link Manager preset",
                ["formatVersion"] = FormatVersion,
                ["name"] = Name,
                ["description"] = Description,
                ["savedUtc"] = SavedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                ["savedBy"] = SavedBy,
                ["options"] = new Dictionary<string, object>
                {
                    ["placement"] = Options.Placement.ToString(),
                    ["attachment"] = Options.Attachment,
                    ["pin"] = Options.Pin,
                    ["worksetMode"] = Options.WorksetMode.ToString(),
                    ["worksetName"] = Options.WorksetName ?? string.Empty,
                    ["worksetPattern"] = Options.WorksetPattern ?? string.Empty
                },
                ["models"] = Models.Select(m => (object)new Dictionary<string, object>
                {
                    ["name"] = m.Name,
                    ["folder"] = m.FolderPath,
                    ["project"] = m.ProjectName,
                    ["region"] = m.Region,
                    ["projectGuid"] = m.ProjectGuid,
                    ["modelGuid"] = m.ModelGuid,
                    ["accProjectId"] = m.AccProjectId,
                    ["accItemId"] = m.AccItemId,
                    ["workset"] = m.Workset ?? string.Empty
                }).ToList()
            };
            return Json.Write(root);
        }

        public static LinkPreset FromJson(string text)
        {
            object root = Json.Parse(text);
            if (Json.Obj(root) == null) throw new FormatException("This file is not an AB Link Manager preset.");

            var preset = new LinkPreset
            {
                Name = Json.Str(root, "name") ?? string.Empty,
                Description = Json.Str(root, "description") ?? string.Empty,
                SavedBy = Json.Str(root, "savedBy") ?? string.Empty,
                SavedUtc = DateTime.TryParse(Json.Str(root, "savedUtc"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime saved) ? saved : DateTime.MinValue
            };

            object o = Json.Get(root, "options");
            preset.Options.Placement = ParseEnum(Json.Str(o, "placement"), LinkPlacement.InternalOrigin);
            preset.Options.Attachment = Json.Bool(o, "attachment") ?? false;
            preset.Options.Pin = Json.Bool(o, "pin") ?? true;
            preset.Options.WorksetMode = ParseEnum(Json.Str(o, "worksetMode"), WorksetMode.Pattern);
            preset.Options.WorksetName = Json.Str(o, "worksetName") ?? string.Empty;
            preset.Options.WorksetPattern = Json.Str(o, "worksetPattern") ?? WorksetPattern.Default;

            foreach (object m in Json.Arr(root, "models"))
            {
                var model = new PresetModel
                {
                    Name = Json.Str(m, "name") ?? string.Empty,
                    FolderPath = Json.Str(m, "folder") ?? string.Empty,
                    ProjectName = Json.Str(m, "project") ?? string.Empty,
                    Region = Json.Str(m, "region") ?? string.Empty,
                    ProjectGuid = Json.Str(m, "projectGuid") ?? string.Empty,
                    ModelGuid = Json.Str(m, "modelGuid") ?? string.Empty,
                    AccProjectId = Json.Str(m, "accProjectId") ?? string.Empty,
                    AccItemId = Json.Str(m, "accItemId") ?? string.Empty,
                    Workset = Json.Str(m, "workset") ?? string.Empty
                };
                if (model.Name.Length > 0 || model.ModelGuid.Length > 0) preset.Models.Add(model);
            }
            return preset;
        }

        private static T ParseEnum<T>(string text, T fallback) where T : struct =>
            Enum.TryParse(text, true, out T value) ? value : fallback;
    }

    /// <summary>One model in a preset.</summary>
    public sealed class PresetModel
    {
        public string Name { get; set; } = string.Empty;
        public string FolderPath { get; set; } = string.Empty;
        public string ProjectName { get; set; } = string.Empty;

        /// <summary>Cloud region as Revit's ModelPathUtils expects it ("US", "EMEA", ...).</summary>
        public string Region { get; set; } = string.Empty;

        public string ProjectGuid { get; set; } = string.Empty;
        public string ModelGuid { get; set; } = string.Empty;

        /// <summary>APS ids - optional, used only to show ACC details.</summary>
        public string AccProjectId { get; set; } = string.Empty;
        public string AccItemId { get; set; } = string.Empty;

        /// <summary>Workset for this model only; empty means "use the preset's options".</summary>
        public string Workset { get; set; } = string.Empty;

        public bool HasCloudIdentity => Guid.TryParse(ProjectGuid, out _) && Guid.TryParse(ModelGuid, out _);
    }
}
