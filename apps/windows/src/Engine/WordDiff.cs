using System;
using System.Collections.Generic;
using System.Text;

namespace Conflictz.Engine
{
    public struct Span
    {
        public int Start, End;
        public Span(int start, int end) { Start = start; End = end; }
    }

    /// <summary>Sub-line comparison: highlights inside a line and the "combine both" suggestion.</summary>
    public static class WordDiff
    {
        /// <summary>Beyond this many tokens the highlight stops helping and only costs time.</summary>
        const int MaxTokens = 6000;

        /// <summary>Words, runs of blanks and single symbols. Concatenating the tokens gives the input back.</summary>
        public static List<string> Tokenize(string text)
        {
            var tokens = new List<string>();
            int i = 0;
            while (i < text.Length)
            {
                int start = i;
                char ch = text[i];
                if (IsWord(ch)) while (i < text.Length && IsWord(text[i])) i++;
                else if (ch == ' ' || ch == '\t') while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
                else if (char.IsHighSurrogate(ch) && i + 1 < text.Length) i += 2;
                else i++;
                tokens.Add(text.Substring(start, i - start));
            }
            return tokens;
        }

        static bool IsWord(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

        /// <summary>
        /// Changed character ranges per line of <paramref name="side"/> relative to
        /// <paramref name="other"/>. Null entries mean "the whole line changed".
        /// </summary>
        public static Span[][] Highlight(IList<string> other, IList<string> side, bool ignoreWhitespace)
        {
            var result = new Span[side.Count][];
            if (other.Count == 0) return result;

            var a = Tokenize(string.Join("\n", other));
            var b = Tokenize(string.Join("\n", side));
            if (a.Count > MaxTokens || b.Count > MaxTokens) return result;

            var hunks = Diff(a, b, ignoreWhitespace);
            var marks = new List<Span>[side.Count];
            var lineLength = new int[side.Count];
            for (int i = 0; i < side.Count; i++) { marks[i] = new List<Span>(); lineLength[i] = side[i].Length; }

            int line = 0, column = 0, next = 0;
            for (int t = 0; t < b.Count; t++)
            {
                while (next < hunks.Count && hunks[next].BEnd <= t) next++;
                bool changed = next < hunks.Count && t >= hunks[next].BStart && t < hunks[next].BEnd;
                if (b[t] == "\n") { line++; column = 0; continue; }
                int end = column + b[t].Length;
                if (changed)
                {
                    var list = marks[line];
                    if (list.Count > 0 && list[list.Count - 1].End == column) list[list.Count - 1] = new Span(list[list.Count - 1].Start, end);
                    else list.Add(new Span(column, end));
                }
                column = end;
            }

            for (int i = 0; i < side.Count; i++)
            {
                int covered = 0;
                foreach (var span in marks[i]) covered += span.End - span.Start;
                bool mostly = lineLength[i] > 0 && covered >= lineLength[i] * 0.75;
                result[i] = mostly ? null : marks[i].ToArray();
            }
            return result;
        }

        static List<Hunk> Diff(List<string> a, List<string> b, bool ignoreWhitespace)
        {
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            if (!ignoreWhitespace) return Join(LineDiff.Compute(LineDiff.Intern(a, ids), LineDiff.Intern(b, ids)), a);
            return Join(LineDiff.Compute(LineDiff.Intern(a.ConvertAll(Blank), ids), LineDiff.Intern(b.ConvertAll(Blank), ids)), a);
        }

        static string Blank(string token) => token[0] == ' ' || token[0] == '\t' ? " " : token;

        /// <summary>Two changes separated by a lone blank or symbol read better as one.</summary>
        static List<Hunk> Join(List<Hunk> hunks, List<string> a)
        {
            var joined = new List<Hunk>();
            foreach (var hunk in hunks)
            {
                if (joined.Count > 0)
                {
                    var last = joined[joined.Count - 1];
                    if (hunk.AStart - last.AEnd == 1 && a[last.AEnd] != "\n" && !IsWord(a[last.AEnd][0]))
                    {
                        joined[joined.Count - 1] = new Hunk(last.AStart, hunk.AEnd, last.BStart, hunk.BEnd);
                        continue;
                    }
                }
                joined.Add(hunk);
            }
            return joined;
        }

        /// <summary>
        /// Three-way merge at word level. Succeeds only when the two sides touched
        /// different words with something unchanged in between, so the outcome is
        /// unambiguous; otherwise returns null and the person decides.
        /// </summary>
        public static string[] Combine(IList<string> baseLines, IList<string> current, IList<string> incoming)
        {
            if (baseLines.Count == 0 || current.Count == 0 || incoming.Count == 0) return null;
            var o = Tokenize(string.Join("\n", baseLines));
            var a = Tokenize(string.Join("\n", current));
            var b = Tokenize(string.Join("\n", incoming));
            if (o.Count > MaxTokens || a.Count > MaxTokens || b.Count > MaxTokens) return null;

            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            var io = LineDiff.Intern(o, ids);
            var ha = LineDiff.Compute(io, LineDiff.Intern(a, ids));
            var hb = LineDiff.Compute(io, LineDiff.Intern(b, ids));
            if (ha.Count == 0 || hb.Count == 0) return null;
            if (Rewritten(ha, o.Count) || Rewritten(hb, o.Count)) return null;

            var text = new StringBuilder();
            int pos = 0, x = 0, y = 0;
            while (x < ha.Count || y < hb.Count)
            {
                bool takeA = y == hb.Count || (x < ha.Count && ha[x].AStart <= hb[y].AStart);
                if (x < ha.Count && y < hb.Count)
                {
                    var first = takeA ? ha[x] : hb[y];
                    var second = takeA ? hb[y] : ha[x];
                    if (second.AStart <= first.AEnd) return null;
                }
                var hunk = takeA ? ha[x++] : hb[y++];
                for (; pos < hunk.AStart; pos++) text.Append(o[pos]);
                var source = takeA ? a : b;
                for (int t = hunk.BStart; t < hunk.BEnd; t++) text.Append(source[t]);
                pos = hunk.AEnd;
            }
            for (; pos < o.Count; pos++) text.Append(o[pos]);
            return text.ToString().Split('\n');
        }

        /// <summary>When most of the base is gone, matching leftovers are coincidence, not evidence.</summary>
        static bool Rewritten(List<Hunk> hunks, int total)
        {
            int removed = 0;
            foreach (var hunk in hunks) removed += hunk.AEnd - hunk.AStart;
            return removed > total * 0.6;
        }
    }
}
