using System;
using System.Collections.Generic;
using System.Linq;

namespace Conflictz.Engine
{
    /// <summary>Reads and writes git conflict markers (standard, diff3 and zdiff3).</summary>
    public static class Markers
    {
        public sealed class Block
        {
            /// <summary>Lines of the opening and closing markers.</summary>
            public int Open, Close;
            /// <summary>Line of "|||||||", or -1 when the block does not show the base.</summary>
            public int Bar;
            public int Middle;
            /// <summary>How many symbols its markers have.</summary>
            public int Size;
            public string CurrentLabel, IncomingLabel;
        }

        /// <summary>
        /// Length of the marker a line starts with, or 0. Git uses 7 symbols unless the
        /// repository asks for more (conflict-marker-size), so any longer run counts too.
        /// </summary>
        static int Size(string line, char symbol, out string label)
        {
            label = null;
            int size = 0;
            while (size < line.Length && line[size] == symbol) size++;
            if (size < 7) return 0;
            if (size == line.Length) return size;
            if (line[size] != ' ' && line[size] != '\t') return 0;
            label = line.Substring(size + 1).Trim();
            if (label.Length == 0) label = null;
            return size;
        }

        static bool IsSeparator(string line, int size) => line.Length == size && Size(line, '=', out _) == size;

        /// <summary>A line only git writes. "=======" is left out: it is also a common underline.</summary>
        public static bool IsMarker(string line) => Size(line, '<', out _) > 0 || Size(line, '>', out _) > 0 || Size(line, '|', out _) > 0;

        /// <summary>
        /// Complete conflict blocks, in order. The text of a side may itself contain
        /// "=======" (a heading in Markdown); <paramref name="fit"/> then scores how well the
        /// parts around a candidate match the original sides (0 is not at all). It receives
        /// the part and the lines right before and after the block, null at the file's edges.
        /// </summary>
        public static List<Block> Find(IList<string> lines, Func<Side, string[], string, string, int> fit = null)
        {
            var blocks = new List<Block>();
            for (int n = 0; n < lines.Count; n++)
            {
                int size = Size(lines[n], '<', out string current);
                if (size == 0) continue;
                var block = new Block { Open = n, Size = size, Bar = -1, Close = -1, CurrentLabel = current };
                var separators = new List<int>();
                for (int k = n + 1; k < lines.Count; k++)
                {
                    if (Size(lines[k], '<', out _) == size) break;
                    if (Size(lines[k], '>', out block.IncomingLabel) == size) { block.Close = k; break; }
                    if (separators.Count == 0 && block.Bar < 0 && Size(lines[k], '|', out _) == size) block.Bar = k;
                    else if (IsSeparator(lines[k], size)) separators.Add(k);
                }
                if (block.Close < 0 || separators.Count == 0) continue;
                block.Middle = separators[0];
                if (separators.Count > 1 && fit != null)
                {
                    string before = n > 0 ? lines[n - 1] : null, after = block.Close + 1 < lines.Count ? lines[block.Close + 1] : null;
                    int best = 0;
                    foreach (int s in separators)
                    {
                        int a = fit(Side.Current, Part(lines, n + 1, block.Bar >= 0 ? block.Bar : s), before, after), b = fit(Side.Incoming, Part(lines, s + 1, block.Close), before, after);
                        if (a == 0 || b == 0 || a + b <= best) continue;
                        best = a + b;
                        block.Middle = s;
                    }
                }
                blocks.Add(block);
                n = block.Close;
            }
            return blocks;
        }

        static string[] Part(IList<string> lines, int from, int to)
        {
            var part = new string[Math.Max(0, to - from)];
            for (int i = 0; i < part.Length; i++) part[i] = lines[from + i];
            return part;
        }

        public static string[] CurrentPart(IList<string> lines, Block b) => Part(lines, b.Open + 1, b.Bar >= 0 ? b.Bar : b.Middle);
        public static string[] BasePart(IList<string> lines, Block b) => b.Bar < 0 ? null : Part(lines, b.Bar + 1, b.Middle);
        public static string[] IncomingPart(IList<string> lines, Block b) => Part(lines, b.Middle + 1, b.Close);

        /// <summary>
        /// Whether a file with markers is exactly the merge of two given results: the
        /// automatic merge with every conflict answered one way, and answered the other.
        /// Follows every reading of ambiguous lines at once, so text that looks like a
        /// marker cannot mislead it. A missing newline at the end does not count: git has
        /// to add one before its own markers.
        /// </summary>
        public static bool Describes(IList<string> lines, IList<string> asCurrent, IList<string> asIncoming)
        {
            int Trim(IList<string> list) => list.Count > 0 && list[list.Count - 1].Length == 0 ? list.Count - 1 : list.Count;
            int count = Trim(lines), currentCount = Trim(asCurrent), incomingCount = Trim(asIncoming);
            // Place in the block (0 outside, 1 current, 2 base, 3 incoming), its marker size and lines used of each side.
            var states = new HashSet<(int, int, int, int)> { (0, 0, 0, 0) };
            for (int n = 0; n < count && states.Count > 0; n++)
            {
                string line = lines[n];
                var next = new HashSet<(int, int, int, int)>();
                int opens = Size(line, '<', out _), bars = Size(line, '|', out _), closes = Size(line, '>', out _);
                foreach (var (place, size, c, i) in states)
                {
                    bool fitsCurrent = c < currentCount && asCurrent[c] == line, fitsIncoming = i < incomingCount && asIncoming[i] == line;
                    switch (place)
                    {
                        case 0:
                            if (fitsCurrent && fitsIncoming) next.Add((0, 0, c + 1, i + 1));
                            if (opens > 0) next.Add((1, opens, c, i));
                            break;
                        case 1:
                            if (fitsCurrent) next.Add((1, size, c + 1, i));
                            if (bars == size) next.Add((2, size, c, i));
                            if (IsSeparator(line, size)) next.Add((3, size, c, i));
                            break;
                        case 2:
                            next.Add((2, size, c, i));
                            if (IsSeparator(line, size)) next.Add((3, size, c, i));
                            break;
                        default:
                            if (fitsIncoming) next.Add((3, size, c, i + 1));
                            if (closes == size) next.Add((0, 0, c, i));
                            break;
                    }
                }
                states = next;
            }
            return states.Contains((0, 0, currentCount, incomingCount));
        }

        public static void Write(List<string> output, MergeInput input, Segment s, string currentLabel, string incomingLabel)
        {
            string Marker(char symbol) => new string(symbol, input.MarkerSize);
            output.Add(Marker('<') + " " + currentLabel);
            output.AddRange(input.SideLines(s, Side.Current));
            if (input.HasBase && input.MarkersShowBase)
            {
                output.Add(Marker('|') + " BASE");
                output.AddRange(input.BaseLines(s));
            }
            output.Add(Marker('='));
            output.AddRange(input.SideLines(s, Side.Incoming));
            output.Add(Marker('>') + " " + incomingLabel);
        }
    }
}
