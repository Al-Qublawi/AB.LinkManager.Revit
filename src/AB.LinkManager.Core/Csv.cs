using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AB.LinkManager.Core
{
    /// <summary>
    /// CSV files Excel opens directly and correctly: UTF-8 with BOM, quoted where needed, and values
    /// Excel would rewrite (formulas like "+ Link_A", numbers like "01", dates like "3-4") written as
    /// ="..." so Excel shows the text exactly. Shared with AB Worksets Manager.
    /// </summary>
    public static class Csv
    {
        private static readonly Regex NumberOrDate =
            new Regex(@"^\s*[0-9][0-9\s.,/:-]*\s*$|^\s*[0-9.]+[eE][+-]?[0-9]+\s*$", RegexOptions.Compiled);

        public static void Write(string path, IEnumerable<string> header, IEnumerable<IEnumerable<string>> rows)
        {
            var sb = new StringBuilder();
            sb.Append(Line(header)).Append("\r\n");
            foreach (var row in rows) sb.Append(Line(row)).Append("\r\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        public static string Line(IEnumerable<string> cells)
        {
            var sb = new StringBuilder();
            bool first = true;
            foreach (string cell in cells)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(Escape(cell));
            }
            return sb.ToString();
        }

        public static string Escape(string cell)
        {
            string value = cell ?? string.Empty;
            if (value.Length > 0 && ("=+-@".IndexOf(value[0]) >= 0 || NumberOrDate.IsMatch(value)))
                value = "=\"" + value.Replace("\"", "\"\"") + "\"";
            bool quote = value.IndexOfAny(new[] { ',', ';', '"', '\r', '\n', '\t' }) >= 0 || value.StartsWith(" ") || value.EndsWith(" ");
            return quote ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
        }
    }
}
