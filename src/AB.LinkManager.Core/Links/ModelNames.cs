using System;

namespace AB.LinkManager.Core
{
    /// <summary>How model and link names are compared across ACC, Revit and cloud paths.</summary>
    public static class ModelNames
    {
        /// <summary>Model names compare without regard to case, as Revit and ACC do.</summary>
        public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

        /// <summary>
        /// "  Arch Model.rvt " -> "Arch Model". Trims and drops a trailing ".rvt", so an ACC file name,
        /// a RevitLinkType name and a file path's last part compare equal.
        /// </summary>
        public static string Normalize(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            string n = name.Trim();
            int slash = Math.Max(n.LastIndexOf('\\'), n.LastIndexOf('/'));
            if (slash >= 0) n = n.Substring(slash + 1);
            if (n.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            return n.Trim();
        }

        public static bool Same(string a, string b) => Comparer.Equals(Normalize(a), Normalize(b));

        /// <summary>
        /// The ACC project name in a Revit cloud path, e.g. "Autodesk Docs://My Project/Arch.rvt" or
        /// "BIM 360://My Project/Project Files/Arch.rvt" -> "My Project". Null for a local or server path.
        /// </summary>
        public static string CloudProjectName(string pathName)
        {
            if (string.IsNullOrEmpty(pathName)) return null;
            int scheme = pathName.IndexOf("://", StringComparison.Ordinal);
            if (scheme < 0) return null;
            string rest = pathName.Substring(scheme + 3);
            int slash = rest.IndexOf('/');
            string project = (slash > 0 ? rest.Substring(0, slash) : rest).Trim();
            return project.Length == 0 ? null : project;
        }
    }
}
