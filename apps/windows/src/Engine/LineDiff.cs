using System;
using System.Collections.Generic;

namespace Conflictz.Engine
{
    /// <summary>A replaced stretch: a[AStart..AEnd) became b[BStart..BEnd). Either side may be empty.</summary>
    public struct Hunk
    {
        public int AStart, AEnd, BStart, BEnd;
        public Hunk(int aStart, int aEnd, int bStart, int bEnd) { AStart = aStart; AEnd = aEnd; BStart = bStart; BEnd = bEnd; }
        public override string ToString() => $"[{AStart},{AEnd})->[{BStart},{BEnd})";
    }

    /// <summary>
    /// Diff over interned sequences: anchors on lines that are unique in both
    /// files (patience), Myers' O(ND) inside the gaps, then the same "slider"
    /// compaction git applies so hunks land where a person expects them.
    /// </summary>
    public static class LineDiff
    {
        /// <summary>Edit distance after which a gap is reported as fully replaced instead of searched further.</summary>
        const int MaxCost = 3000;

        public static List<Hunk> Compute(IList<string> a, IList<string> b)
        {
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            return Compute(Intern(a, ids), Intern(b, ids), i => Indent(a[i]), i => Indent(b[i]));
        }

        public static int[] Intern(IList<string> items, Dictionary<string, int> ids)
        {
            var result = new int[items.Count];
            for (int i = 0; i < result.Length; i++)
            {
                if (!ids.TryGetValue(items[i], out int id)) ids[items[i]] = id = ids.Count;
                result[i] = id;
            }
            return result;
        }

        public static List<Hunk> Compute(int[] a, int[] b, Func<int, int> indentA = null, Func<int, int> indentB = null)
        {
            // One slot of padding on each end so the compaction can look around freely.
            var ca = new bool[a.Length + 2];
            var cb = new bool[b.Length + 2];
            Diff(a, 0, a.Length, b, 0, b.Length, ca, cb, 0);
            Compact(a, ca, cb, b.Length, indentA);
            Compact(b, cb, ca, a.Length, indentB);
            return Collect(ca, cb, a.Length, b.Length);
        }

        static List<Hunk> Collect(bool[] ca, bool[] cb, int n, int m)
        {
            var hunks = new List<Hunk>();
            int i = 0, j = 0;
            while (i < n || j < m)
            {
                if ((i < n && ca[i + 1]) || (j < m && cb[j + 1]))
                {
                    int si = i, sj = j;
                    while (i < n && ca[i + 1]) i++;
                    while (j < m && cb[j + 1]) j++;
                    hunks.Add(new Hunk(si, i, sj, j));
                }
                else { i++; j++; }
            }
            return hunks;
        }

        static void Diff(int[] a, int a0, int a1, int[] b, int b0, int b1, bool[] ca, bool[] cb, int depth)
        {
            while (a0 < a1 && b0 < b1 && a[a0] == b[b0]) { a0++; b0++; }
            while (a0 < a1 && b0 < b1 && a[a1 - 1] == b[b1 - 1]) { a1--; b1--; }
            if (a0 == a1) { for (int j = b0; j < b1; j++) cb[j + 1] = true; return; }
            if (b0 == b1) { for (int i = a0; i < a1; i++) ca[i + 1] = true; return; }

            var anchors = depth < 64 ? Anchors(a, a0, a1, b, b0, b1) : null;
            if (anchors != null && anchors.Count > 0)
            {
                int pa = a0, pb = b0;
                foreach (var anchor in anchors)
                {
                    Diff(a, pa, anchor.Key, b, pb, anchor.Value, ca, cb, depth + 1);
                    pa = anchor.Key + 1;
                    pb = anchor.Value + 1;
                }
                Diff(a, pa, a1, b, pb, b1, ca, cb, depth + 1);
                return;
            }
            Myers(a, a0, a1, b, b0, b1, ca, cb);
        }

        /// <summary>Longest increasing run of lines that occur exactly once in both ranges.</summary>
        static List<KeyValuePair<int, int>> Anchors(int[] a, int a0, int a1, int[] b, int b0, int b1)
        {
            var seenA = new Dictionary<int, int>();
            for (int i = a0; i < a1; i++) seenA[a[i]] = seenA.ContainsKey(a[i]) ? -1 : i;
            var seenB = new Dictionary<int, int>();
            for (int j = b0; j < b1; j++) seenB[b[j]] = seenB.ContainsKey(b[j]) ? -1 : j;

            var pairs = new List<KeyValuePair<int, int>>();
            for (int i = a0; i < a1; i++)
                if (seenA[a[i]] == i && seenB.TryGetValue(a[i], out int j) && j >= 0)
                    pairs.Add(new KeyValuePair<int, int>(i, j));
            if (pairs.Count == 0) return null;

            var tails = new List<int>();
            var previous = new int[pairs.Count];
            for (int k = 0; k < pairs.Count; k++)
            {
                int lo = 0, hi = tails.Count;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (pairs[tails[mid]].Value < pairs[k].Value) lo = mid + 1; else hi = mid;
                }
                previous[k] = lo > 0 ? tails[lo - 1] : -1;
                if (lo == tails.Count) tails.Add(k); else tails[lo] = k;
            }
            var result = new List<KeyValuePair<int, int>>();
            for (int k = tails[tails.Count - 1]; k >= 0; k = previous[k]) result.Add(pairs[k]);
            result.Reverse();
            return result;
        }

        /// <summary>Myers' divide and conquer on the middle snake (linear space).</summary>
        static void Myers(int[] a, int a0, int a1, int[] b, int b0, int b1, bool[] ca, bool[] cb)
        {
            while (a0 < a1 && b0 < b1 && a[a0] == b[b0]) { a0++; b0++; }
            while (a0 < a1 && b0 < b1 && a[a1 - 1] == b[b1 - 1]) { a1--; b1--; }
            if (a0 == a1) { for (int j = b0; j < b1; j++) cb[j + 1] = true; return; }
            if (b0 == b1) { for (int i = a0; i < a1; i++) ca[i + 1] = true; return; }

            if (!MiddleSnake(a, a0, a1, b, b0, b1, out int x, out int y))
            {
                for (int i = a0; i < a1; i++) ca[i + 1] = true;
                for (int j = b0; j < b1; j++) cb[j + 1] = true;
                return;
            }
            Myers(a, a0, x, b, b0, y, ca, cb);
            Myers(a, x, a1, b, y, b1, ca, cb);
        }

        static bool MiddleSnake(int[] a, int a0, int a1, int[] b, int b0, int b1, out int sx, out int sy)
        {
            int n = a1 - a0, m = b1 - b0, delta = n - m;
            bool odd = (delta & 1) != 0;
            int max = Math.Min((n + m + 1) / 2, MaxCost);
            int offset = max + 1;
            var forward = new int[2 * max + 3];
            var backward = new int[2 * max + 3];
            for (int i = 0; i < forward.Length; i++) { forward[i] = -1; backward[i] = -1; }
            forward[offset + 1] = 0;
            backward[offset + 1] = 0;

            for (int d = 0; d <= max; d++)
            {
                for (int k = -d; k <= d; k += 2)
                {
                    int x = k == -d || (k != d && forward[offset + k - 1] < forward[offset + k + 1])
                        ? forward[offset + k + 1]
                        : forward[offset + k - 1] + 1;
                    int y = x - k;
                    if (x > n || y > m || x < 0 || y < 0) { forward[offset + k] = x; continue; }
                    while (x < n && y < m && a[a0 + x] == b[b0 + y]) { x++; y++; }
                    forward[offset + k] = x;
                    int back = delta - k;
                    if (odd && back >= -(d - 1) && back <= d - 1 && backward[offset + back] >= 0 && x + backward[offset + back] >= n)
                    {
                        sx = a0 + x; sy = b0 + y;
                        return Splits(a0, a1, b0, b1, sx, sy);
                    }
                }
                for (int k = -d; k <= d; k += 2)
                {
                    int x = k == -d || (k != d && backward[offset + k - 1] < backward[offset + k + 1])
                        ? backward[offset + k + 1]
                        : backward[offset + k - 1] + 1;
                    int y = x - k;
                    if (x > n || y > m || x < 0 || y < 0) { backward[offset + k] = x; continue; }
                    while (x < n && y < m && a[a1 - 1 - x] == b[b1 - 1 - y]) { x++; y++; }
                    backward[offset + k] = x;
                    int front = delta - k;
                    if (!odd && front >= -d && front <= d && forward[offset + front] >= 0 && x + forward[offset + front] >= n)
                    {
                        sx = a1 - x; sy = b1 - y;
                        return Splits(a0, a1, b0, b1, sx, sy);
                    }
                }
            }
            sx = sy = 0;
            return false;
        }

        /// <summary>A split on a corner makes no progress; the caller then reports the gap as replaced.</summary>
        static bool Splits(int a0, int a1, int b0, int b1, int x, int y) =>
            !(x == a0 && y == b0) && !(x == a1 && y == b1);

        // ---- Slider compaction (port of xdiff's xdl_change_compact) ----

        struct Group { public int Start, End; }

        static bool Next(bool[] c, int n, ref Group g)
        {
            if (g.End == n) return false;
            g.Start = g.End + 1;
            for (g.End = g.Start; c[g.End + 1]; g.End++) { }
            return true;
        }

        static bool Previous(bool[] c, ref Group g)
        {
            if (g.Start == 0) return false;
            g.End = g.Start - 1;
            for (g.Start = g.End; c[g.Start]; g.Start--) { }
            return true;
        }

        static bool SlideDown(int[] r, bool[] c, ref Group g)
        {
            if (g.End >= r.Length || r[g.Start] != r[g.End]) return false;
            c[g.Start++ + 1] = false;
            c[g.End++ + 1] = true;
            while (c[g.End + 1]) g.End++;
            return true;
        }

        static bool SlideUp(int[] r, bool[] c, ref Group g)
        {
            if (g.Start == 0 || r[g.Start - 1] != r[g.End - 1]) return false;
            c[--g.Start + 1] = true;
            c[--g.End + 1] = false;
            while (c[g.Start]) g.Start--;
            return true;
        }

        static void Compact(int[] r, bool[] c, bool[] other, int otherLength, Func<int, int> indent)
        {
            var g = new Group();
            var o = new Group();
            while (c[g.End + 1]) g.End++;
            while (other[o.End + 1]) o.End++;

            while (true)
            {
                if (g.End != g.Start)
                {
                    int size, earliest, matching;
                    do
                    {
                        size = g.End - g.Start;
                        matching = -1;
                        while (SlideUp(r, c, ref g)) Previous(other, ref o);
                        earliest = g.End;
                        if (o.End > o.Start) matching = g.End;
                        while (SlideDown(r, c, ref g))
                        {
                            Next(other, otherLength, ref o);
                            if (o.End > o.Start) matching = g.End;
                        }
                    } while (size != g.End - g.Start);

                    if (g.End != earliest)
                    {
                        if (matching != -1)
                        {
                            while (o.End == o.Start && SlideUp(r, c, ref g)) Previous(other, ref o);
                        }
                        else if (indent != null)
                        {
                            int length = g.End - g.Start, best = g.End, bestScore = int.MaxValue;
                            for (int end = Math.Max(earliest, g.End - 100); end <= g.End; end++)
                            {
                                int score = SplitScore(indent, end - length, r.Length) + SplitScore(indent, end, r.Length);
                                if (score <= bestScore) { bestScore = score; best = end; }
                            }
                            while (g.End > best && SlideUp(r, c, ref g)) Previous(other, ref o);
                        }
                    }
                }
                if (!Next(c, r.Length, ref g)) break;
                Next(other, otherLength, ref o);
            }
        }

        /// <summary>Cheaper where a block naturally starts: right after a blank line, at low indentation.</summary>
        static int SplitScore(Func<int, int> indent, int at, int count)
        {
            if (at >= count) return 0;
            int own = indent(at);
            int before = at > 0 ? indent(at - 1) : -1;
            int score = own < 0 ? 6 : own * 2;
            if (before < 0) score -= 3;
            return score;
        }

        /// <summary>Leading whitespace width, or -1 for a blank line.</summary>
        static int Indent(string line)
        {
            int width = 0;
            foreach (char ch in line)
            {
                if (ch == ' ') width++;
                else if (ch == '\t') width += 4;
                else return Math.Min(width, 200);
            }
            return -1;
        }
    }
}
