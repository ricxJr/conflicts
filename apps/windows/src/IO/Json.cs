using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Conflictz.IO
{
    /// <summary>Just enough JSON for the settings file, without loading another framework assembly.</summary>
    public static class Json
    {
        public static object Parse(string text)
        {
            int i = 0;
            var value = Value(text, ref i);
            Blank(text, ref i);
            if (i != text.Length) throw new FormatException("trailing data at " + i);
            return value;
        }

        static void Blank(string s, ref int i) { while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == '\uFEFF')) i++; }

        static object Value(string s, ref int i)
        {
            Blank(s, ref i);
            if (i >= s.Length) throw new FormatException("unexpected end");
            switch (s[i])
            {
                case '{':
                    var map = new Dictionary<string, object>();
                    for (i++; ;)
                    {
                        Blank(s, ref i);
                        if (Take(s, ref i, '}')) return map;
                        if (map.Count > 0) { Expect(s, ref i, ','); Blank(s, ref i); }
                        string key = String(s, ref i);
                        Blank(s, ref i);
                        Expect(s, ref i, ':');
                        map[key] = Value(s, ref i);
                    }
                case '[':
                    var list = new List<object>();
                    for (i++; ;)
                    {
                        Blank(s, ref i);
                        if (Take(s, ref i, ']')) return list;
                        if (list.Count > 0) Expect(s, ref i, ',');
                        list.Add(Value(s, ref i));
                    }
                case '"': return String(s, ref i);
                case 't': return Word(s, ref i, "true", true);
                case 'f': return Word(s, ref i, "false", false);
                case 'n': return Word(s, ref i, "null", null);
                default:
                    int start = i;
                    while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
                    return double.Parse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }

        static bool Take(string s, ref int i, char ch)
        {
            if (i >= s.Length || s[i] != ch) return false;
            i++;
            return true;
        }

        static void Expect(string s, ref int i, char ch) { if (!Take(s, ref i, ch)) throw new FormatException($"expected '{ch}' at {i}"); }

        static object Word(string s, ref int i, string word, object value)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) throw new FormatException("unexpected token at " + i);
            i += word.Length;
            return value;
        }

        static string String(string s, ref int i)
        {
            Expect(s, ref i, '"');
            var text = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("unterminated string");
                char ch = s[i++];
                if (ch == '"') return text.ToString();
                if (ch != '\\') { text.Append(ch); continue; }
                if (i >= s.Length) throw new FormatException("unterminated string");
                ch = s[i++];
                switch (ch)
                {
                    case 'n': text.Append('\n'); break;
                    case 't': text.Append('\t'); break;
                    case 'r': text.Append('\r'); break;
                    case 'b': text.Append('\b'); break;
                    case 'f': text.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new FormatException("bad escape");
                        text.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: text.Append(ch); break;
                }
            }
        }

        public static string Write(object value)
        {
            var output = new StringBuilder();
            Write(value, output, 0);
            return output.ToString();
        }

        static void Write(object value, StringBuilder output, int depth)
        {
            string pad = new string(' ', depth * 2 + 2);
            switch (value)
            {
                case null: output.Append("null"); break;
                case bool flag: output.Append(flag ? "true" : "false"); break;
                case string text: Quote(text, output); break;
                case IDictionary<string, object> map:
                    if (map.Count == 0) { output.Append("{}"); break; }
                    output.Append("{\n");
                    int written = 0;
                    foreach (var pair in map.OrderBy(p => p.Key, StringComparer.Ordinal))
                    {
                        output.Append(pad);
                        Quote(pair.Key, output);
                        output.Append(": ");
                        Write(pair.Value, output, depth + 1);
                        output.Append(++written < map.Count ? ",\n" : "\n");
                    }
                    output.Append(' ', depth * 2).Append('}');
                    break;
                case System.Collections.IEnumerable items:
                    var all = items.Cast<object>().ToList();
                    output.Append('[');
                    for (int i = 0; i < all.Count; i++)
                    {
                        if (i > 0) output.Append(", ");
                        Write(all[i], output, depth + 1);
                    }
                    output.Append(']');
                    break;
                default: output.Append(Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture)); break;
            }
        }

        static void Quote(string text, StringBuilder output)
        {
            output.Append('"');
            foreach (char ch in text)
            {
                if (ch == '"' || ch == '\\') output.Append('\\').Append(ch);
                else if (ch < ' ') output.Append("\\u").Append(((int)ch).ToString("x4"));
                else output.Append(ch);
            }
            output.Append('"');
        }
    }
}
