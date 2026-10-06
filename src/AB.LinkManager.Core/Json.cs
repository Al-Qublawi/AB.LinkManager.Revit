using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AB.LinkManager.Core
{
    /// <summary>
    /// A deliberately small JSON reader and writer.
    ///
    /// Parsed values are plain .NET objects:
    ///     object  -> Dictionary&lt;string, object&gt;   (keys compared case-sensitively, as JSON does)
    ///     array   -> List&lt;object&gt;
    ///     string  -> string,  number -> double,  true/false -> bool,  null -> null
    ///
    /// Read nested values with the null-safe helpers instead of casting by hand:
    ///     string name = Json.Str(item, "attributes", "displayName");
    ///     foreach (object el in Json.Arr(root, "data")) { ... }
    ///
    /// Why not System.Text.Json: on Revit 2022-2024 (.NET Framework 4.8) it is a separate DLL, and a
    /// second copy of it in the Revit process - other add-ins ship their own - is a classic source of
    /// "could not load file or assembly" failures. This file has no such risk.
    /// </summary>
    public static class Json
    {
        // ------------------------------------------------------------------ reading

        /// <summary>Parses JSON text. Throws FormatException with the position on malformed input.</summary>
        public static object Parse(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            var reader = new Reader(text);
            object value = reader.ReadValue();
            reader.SkipWhitespace();
            if (!reader.AtEnd) throw reader.Error("Unexpected text after the JSON value");
            return value;
        }

        /// <summary>The value at a path of object keys, or null when any step is missing.</summary>
        public static object Get(object node, params string[] path)
        {
            object current = node;
            foreach (string key in path)
            {
                if (!(current is Dictionary<string, object> obj) || !obj.TryGetValue(key, out current)) return null;
            }
            return current;
        }

        public static string Str(object node, params string[] path) => Get(node, path) as string;

        public static Dictionary<string, object> Obj(object node, params string[] path) =>
            Get(node, path) as Dictionary<string, object>;

        /// <summary>The array at the path, or an empty list - so a foreach never needs a null check.</summary>
        public static List<object> Arr(object node, params string[] path) =>
            Get(node, path) as List<object> ?? new List<object>();

        public static long? Long(object node, params string[] path) =>
            Get(node, path) is double d ? (long?)d : null;

        public static bool? Bool(object node, params string[] path) =>
            Get(node, path) is bool b ? (bool?)b : null;

        // ------------------------------------------------------------------ writing

        /// <summary>
        /// Writes dictionaries (string keys), lists/arrays, strings, numbers, bools and null as indented JSON.
        /// </summary>
        public static string Write(object value)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object value, int indent)
        {
            switch (value)
            {
                case null: sb.Append("null"); return;
                case string s: WriteString(sb, s); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); return;
                case float f: sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); return;
                case int or long or short or byte or decimal:
                    sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture)); return;
                case IDictionary dict:
                    WriteObject(sb, dict, indent); return;
                case IEnumerable list:
                    WriteArray(sb, list, indent); return;
                default:
                    WriteString(sb, Convert.ToString(value, CultureInfo.InvariantCulture)); return;
            }
        }

        private static void WriteObject(StringBuilder sb, IDictionary dict, int indent)
        {
            if (dict.Count == 0) { sb.Append("{}"); return; }
            sb.Append("{\n");
            bool first = true;
            foreach (DictionaryEntry entry in dict)
            {
                if (!first) sb.Append(",\n");
                first = false;
                sb.Append(' ', (indent + 1) * 2);
                WriteString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture));
                sb.Append(": ");
                WriteValue(sb, entry.Value, indent + 1);
            }
            sb.Append('\n').Append(' ', indent * 2).Append('}');
        }

        private static void WriteArray(StringBuilder sb, IEnumerable list, int indent)
        {
            var items = new List<object>();
            foreach (object item in list) items.Add(item);
            if (items.Count == 0) { sb.Append("[]"); return; }
            sb.Append("[\n");
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append(",\n");
                sb.Append(' ', (indent + 1) * 2);
                WriteValue(sb, items[i], indent + 1);
            }
            sb.Append('\n').Append(' ', indent * 2).Append(']');
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ------------------------------------------------------------------ parser

        private sealed class Reader
        {
            private readonly string _s;
            private int _i;

            public Reader(string s) { _s = s; }

            public bool AtEnd => _i >= _s.Length;

            public FormatException Error(string what) =>
                new FormatException(what + " at character " + _i + ".");

            public void SkipWhitespace()
            {
                while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
            }

            public object ReadValue()
            {
                SkipWhitespace();
                if (AtEnd) throw Error("Unexpected end of JSON");
                char c = _s[_i];
                switch (c)
                {
                    case '{': return ReadObject();
                    case '[': return ReadArray();
                    case '"': return ReadString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                        throw Error("Unexpected character '" + c + "'");
                }
            }

            private Dictionary<string, object> ReadObject()
            {
                var obj = new Dictionary<string, object>(StringComparer.Ordinal);
                _i++; // {
                SkipWhitespace();
                if (Peek('}')) { _i++; return obj; }
                while (true)
                {
                    SkipWhitespace();
                    if (!Peek('"')) throw Error("Expected a property name");
                    string key = ReadString();
                    SkipWhitespace();
                    if (!Peek(':')) throw Error("Expected ':'");
                    _i++;
                    obj[key] = ReadValue();
                    SkipWhitespace();
                    if (Peek(',')) { _i++; continue; }
                    if (Peek('}')) { _i++; return obj; }
                    throw Error("Expected ',' or '}'");
                }
            }

            private List<object> ReadArray()
            {
                var list = new List<object>();
                _i++; // [
                SkipWhitespace();
                if (Peek(']')) { _i++; return list; }
                while (true)
                {
                    list.Add(ReadValue());
                    SkipWhitespace();
                    if (Peek(',')) { _i++; continue; }
                    if (Peek(']')) { _i++; return list; }
                    throw Error("Expected ',' or ']'");
                }
            }

            private string ReadString()
            {
                _i++; // opening quote
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd) throw Error("Unterminated string");
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (AtEnd) throw Error("Unterminated escape");
                    char e = _s[_i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_i + 4 > _s.Length) throw Error("Bad \\u escape");
                            sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            _i += 4;
                            break;
                        default: throw Error("Bad escape '\\" + e + "'");
                    }
                }
            }

            private double ReadNumber()
            {
                int start = _i;
                while (_i < _s.Length && "+-0123456789.eE".IndexOf(_s[_i]) >= 0) _i++;
                string token = _s.Substring(start, _i - start);
                if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    throw Error("Bad number '" + token + "'");
                return d;
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) throw Error("Expected '" + word + "'");
                _i += word.Length;
            }

            private bool Peek(char c) => _i < _s.Length && _s[_i] == c;
        }
    }
}
