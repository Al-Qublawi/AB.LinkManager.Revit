using System;
using System.Collections.Generic;
using System.Text;

namespace AB.LinkManager.Core
{
    /// <summary>
    /// What makes a workset name acceptable to Revit, checked before Revit is asked.
    /// Shared with AB Worksets Manager, where every rule was checked live against Workset.Create.
    /// </summary>
    public static class WorksetNames
    {
        /// <summary>Characters Revit refuses in workset names.</summary>
        public const string ProhibitedCharacters = "\\:{}[]|;<>?`~";

        /// <summary>Revit compares workset names without regard to case.</summary>
        public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

        /// <summary>Null when the name is fine, otherwise why not, in words for the user.</summary>
        public static string Problem(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "The workset name is empty.";
            var bad = new List<string>();
            foreach (char c in name)
            {
                if (ProhibitedCharacters.IndexOf(c) < 0 && !char.IsControl(c)) continue;
                string shown = char.IsControl(c) ? "(tab or control character)" : c.ToString();
                if (!bad.Contains(shown)) bad.Add(shown);
            }
            return bad.Count == 0 ? null : "Revit does not allow " + string.Join(" ", bad) + " in a workset name.";
        }

        /// <summary>
        /// Makes any text an acceptable name: prohibited characters become '-', runs of spaces collapse
        /// to one, ends are trimmed. Empty input gives an empty string.
        /// </summary>
        public static string Sanitize(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            bool lastSpace = false;
            foreach (char raw in text)
            {
                char c = ProhibitedCharacters.IndexOf(raw) >= 0 || char.IsControl(raw) ? '-' : raw;
                if (char.IsWhiteSpace(c))
                {
                    if (!lastSpace) sb.Append(' ');
                    lastSpace = true;
                    continue;
                }
                lastSpace = false;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }
    }
}
