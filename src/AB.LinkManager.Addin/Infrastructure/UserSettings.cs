using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AB.LinkManager.Core;

namespace AB.LinkManager.Addin.Infrastructure
{
    /// <summary>
    /// The user's own choices in %LOCALAPPDATA%\AB Adv Tools\LinkManager\settings.ini - plain
    /// "key=value" lines, readable and editable. A missing or broken file simply means defaults.
    /// </summary>
    internal static class UserSettings
    {
        public static string Folder => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AB Adv Tools", "LinkManager");

        private static string FilePath => Path.Combine(Folder, "settings.ini");

        private static Dictionary<string, string> _values;

        // ------------------------------------------------------------------ typed settings

        /// <summary>The last link options used - the next batch starts from them.</summary>
        public static LinkOptions LinkOptions
        {
            get
            {
                return new LinkOptions
                {
                    Placement = Enum("Placement", LinkPlacement.InternalOrigin),
                    Attachment = Get("Attachment") == "1",
                    Pin = Get("Pin") != "0",
                    WorksetMode = Enum("WorksetMode", WorksetMode.Pattern),
                    WorksetName = Get("WorksetName"),
                    WorksetPattern = Get("WorksetPattern").Length > 0 ? Get("WorksetPattern") : WorksetPattern.Default
                };
            }
            set
            {
                Set("Placement", value.Placement.ToString());
                Set("Attachment", value.Attachment ? "1" : "0");
                Set("Pin", value.Pin ? "1" : "0");
                Set("WorksetMode", value.WorksetMode.ToString());
                Set("WorksetName", value.WorksetName);
                Set("WorksetPattern", value.WorksetPattern);
            }
        }

        /// <summary>Where presets are kept. Point it at a shared folder so a whole team uses the same ones.</summary>
        public static string PresetFolder
        {
            get
            {
                string folder = Get("PresetFolder");
                return folder.Length > 0 ? folder : Path.Combine(Folder, "Presets");
            }
            set => Set("PresetFolder", value);
        }

        /// <summary>The ACC project the browser showed last (for local host models, which have none of their own).</summary>
        public static string LastProjectId
        {
            get => Get("LastProjectId");
            set => Set("LastProjectId", value);
        }

        /// <summary>Where the last cloud model list was saved (Model List tab).</summary>
        public static string ModelListFolder
        {
            get => Get("ModelListFolder");
            set => Set("ModelListFolder", value);
        }

        public static double WindowWidth
        {
            get => double.TryParse(Get("WindowWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out double w) ? w : 0;
            set => Set("WindowWidth", value.ToString("0", CultureInfo.InvariantCulture));
        }

        public static double WindowHeight
        {
            get => double.TryParse(Get("WindowHeight"), NumberStyles.Float, CultureInfo.InvariantCulture, out double h) ? h : 0;
            set => Set("WindowHeight", value.ToString("0", CultureInfo.InvariantCulture));
        }

        // ------------------------------------------------------------------ file

        public static void Save()
        {
            try
            {
                Load();
                Directory.CreateDirectory(Folder);
                var sb = new StringBuilder("# AB Link Manager - your settings. Delete this file to return to the defaults.\r\n");
                foreach (var pair in _values.OrderBy(p => p.Key)) sb.Append(pair.Key).Append('=').Append(pair.Value).Append("\r\n");
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Warn("Settings not saved: " + ex.Message); }
        }

        private static string Get(string key)
        {
            Load();
            return _values.TryGetValue(key, out string v) ? v : string.Empty;
        }

        private static void Set(string key, string value)
        {
            Load();
            _values[key] = (value ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static T Enum<T>(string key, T fallback) where T : struct =>
            System.Enum.TryParse(Get(key), true, out T value) ? value : fallback;

        private static void Load()
        {
            if (_values != null) return;
            _values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    int eq = line.IndexOf('=');
                    if (eq > 0) _values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception ex) { Log.Warn("Settings not read: " + ex.Message); }
        }
    }
}
