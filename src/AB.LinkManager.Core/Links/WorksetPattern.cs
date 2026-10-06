using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace AB.LinkManager.Core
{
    /// <summary>
    /// Builds a workset name for each link from a pattern the user types, e.g.
    ///
    ///     "Z-Link-RVT-{FileName}"        ->  Z-Link-RVT-PRJ-ZZ-XX-M3-A-0001
    ///     "Link - {Part5} - {Part4}"     ->  Link - A - M3
    ///     "{Project} / {Folder}"         ->  Tower B - Arch
    ///
    /// Tokens (case does not matter):
    ///     {FileName}   model name without ".rvt"
    ///     {Folder}     name of the ACC folder holding the model
    ///     {Project}    ACC project name
    ///     {Part1}...   pieces of the file name split at '-' and '_' (ISO 19650 fields:
    ///                  {Part1} project, {Part2} originator, ... ; a missing part is left empty)
    ///
    /// The result is always a name Revit accepts: prohibited characters become '-', and separators
    /// left dangling by an empty part ("Link -  - A") are tidied.
    /// </summary>
    public sealed class WorksetPattern
    {
        public const string Default = "Z-Link-RVT-{FileName}";

        /// <summary>The tokens offered in the window, in the order shown.</summary>
        public static readonly string[] Tokens = { "{FileName}", "{Folder}", "{Project}", "{Part1}", "{Part2}", "{Part3}", "{Part4}", "{Part5}", "{Part6}" };

        private static readonly Regex TokenRegex = new Regex(@"\{([A-Za-z]+)(\d*)\}", RegexOptions.Compiled);
        private static readonly char[] PartSeparators = { '-', '_' };

        public WorksetPattern(string pattern)
        {
            Text = string.IsNullOrWhiteSpace(pattern) ? Default : pattern.Trim();
        }

        public string Text { get; }

        /// <summary>The workset name for one model.</summary>
        public string Apply(string fileName, string folderName = null, string projectName = null)
        {
            string stem = ModelNames.Normalize(fileName);
            string[] parts = stem.Split(PartSeparators, StringSplitOptions.RemoveEmptyEntries);

            string expanded = TokenRegex.Replace(Text, m =>
            {
                string token = m.Groups[1].Value;
                string number = m.Groups[2].Value;
                if (number.Length == 0)
                {
                    if (Is(token, "FileName")) return stem;
                    if (Is(token, "Folder")) return folderName ?? string.Empty;
                    if (Is(token, "Project")) return projectName ?? string.Empty;
                }
                else if (Is(token, "Part") && int.TryParse(number, out int n))
                {
                    return n >= 1 && n <= parts.Length ? parts[n - 1] : string.Empty;
                }
                return m.Value; // unknown token: left visible so the user sees the typo
            });

            return Tidy(WorksetNames.Sanitize(expanded));
        }

        /// <summary>Tokens in the pattern this class does not know - typing mistakes to point out.</summary>
        public IList<string> UnknownTokens()
        {
            var unknown = new List<string>();
            foreach (Match m in TokenRegex.Matches(Text))
            {
                string token = m.Groups[1].Value;
                bool known = m.Groups[2].Value.Length == 0
                    ? Is(token, "FileName") || Is(token, "Folder") || Is(token, "Project")
                    : Is(token, "Part") && int.TryParse(m.Groups[2].Value, out int n) && n >= 1;
                if (!known && !unknown.Contains(m.Value)) unknown.Add(m.Value);
            }
            // Braces that are not a token at all, e.g. "{File Name}" or a lone "{".
            string rest = TokenRegex.Replace(Text, string.Empty);
            if (rest.IndexOf('{') >= 0 || rest.IndexOf('}') >= 0) unknown.Add("{ }");
            return unknown;
        }

        /// <summary>Null when the pattern is usable, otherwise what to fix.</summary>
        public string Problem()
        {
            IList<string> unknown = UnknownTokens();
            if (unknown.Count > 0)
                return "Unknown " + (unknown.Count == 1 ? "token " : "tokens ") + string.Join(", ", unknown) +
                       ". Use " + string.Join(" ", Tokens.Take(4)) + " ...";
            if (Apply("A-B-C-D-E-F", "Folder", "Project").Length == 0) return "The pattern makes an empty name.";
            return null;
        }

        public override string ToString() => Text;

        private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>Collapses separators doubled up by an empty token and trims them off the ends.</summary>
        private static string Tidy(string name)
        {
            string s = Regex.Replace(name, @"\s*([-_])(\s*[-_])+\s*", m => m.Value.Contains(" ") ? " " + m.Groups[1].Value + " " : m.Groups[1].Value);
            s = Regex.Replace(s, @"\s{2,}", " ");
            return s.Trim(' ', '-', '_');
        }
    }
}
