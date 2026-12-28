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
            public string CurrentLabel, IncomingLabel;
        }

        static bool Is(string line, char symbol, out string label)
        {
            label = null;
            if (line.Length < 7) return false;
            for (int i = 0; i < 7; i++) if (line[i] != symbol) return false;
            if (line.Length == 7) return true;
            if (line[7] != ' ' && line[7] != '\t') return false;
            label = line.Substring(8).Trim();
            if (label.Length == 0) label = null;
            return true;
        }

        /// <summary>A line only git writes. "=======" is left out: it is also a common underline.</summary>
        public static bool IsMarker(string line) => Is(line, '<', out _) || Is(line, '>', out _) || Is(line, '|', out _);

        /// <summary>
        /// Complete conflict blocks, in order. The text of a side may itself contain
        /// "=======" (a heading in Markdown); <paramref name="belongs"/> then tells whether
        /// the parts around a candidate really come from the two sides.
        /// </summary>
        public static List<Block> Find(IList<string> lines, Func<Side, string[], bool> belongs = null)
        {
            var blocks = new List<Block>();
            for (int n = 0; n < lines.Count; n++)
            {
                if (!Is(lines[n], '<', out string current)) continue;
                var block = new Block { Open = n, Bar = -1, Close = -1, CurrentLabel = current };
                var separators = new List<int>();
                for (int k = n + 1; k < lines.Count; k++)
                {
                    if (Is(lines[k], '<', out _)) break;
                    if (Is(lines[k], '>', out block.IncomingLabel)) { block.Close = k; break; }
                    if (separators.Count == 0 && block.Bar < 0 && Is(lines[k], '|', out _)) block.Bar = k;
                    else if (lines[k] == "=======") separators.Add(k);
                }
                if (block.Close < 0 || separators.Count == 0) continue;
                block.Middle = separators[0];
                if (separators.Count > 1 && belongs != null)
                {
                    int fits = separators.FindIndex(s =>
                        belongs(Side.Current, Part(lines, n + 1, block.Bar >= 0 ? block.Bar : s)) && belongs(Side.Incoming, Part(lines, s + 1, block.Close)));
                    if (fits >= 0) block.Middle = separators[fits];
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
            // Place in the block (0 outside, 1 current, 2 base, 3 incoming) and lines used of each side.
            var states = new HashSet<(int, int, int)> { (0, 0, 0) };
            for (int n = 0; n < count && states.Count > 0; n++)
            {
                string line = lines[n];
                var next = new HashSet<(int, int, int)>();
                foreach (var (place, c, i) in states)
                {
                    bool fitsCurrent = c < currentCount && asCurrent[c] == line, fitsIncoming = i < incomingCount && asIncoming[i] == line;
                    switch (place)
                    {
                        case 0:
                            if (fitsCurrent && fitsIncoming) next.Add((0, c + 1, i + 1));
                            if (Is(line, '<', out _)) next.Add((1, c, i));
                            break;
                        case 1:
                            if (fitsCurrent) next.Add((1, c + 1, i));
                            if (Is(line, '|', out _)) next.Add((2, c, i));
                            if (line == "=======") next.Add((3, c, i));
                            break;
                        case 2:
                            next.Add((2, c, i));
                            if (line == "=======") next.Add((3, c, i));
                            break;
                        default:
                            if (fitsIncoming) next.Add((3, c, i + 1));
                            if (Is(line, '>', out _)) next.Add((0, c, i));
                            break;
                    }
                }
                states = next;
            }
            return states.Contains((0, currentCount, incomingCount));
        }

        public static void Write(List<string> output, MergeInput input, Segment s, string currentLabel, string incomingLabel)
        {
            output.Add("<<<<<<< " + currentLabel);
            output.AddRange(input.SideLines(s, Side.Current));
            if (input.HasBase && input.MarkersShowBase)
            {
                output.Add("||||||| BASE");
                output.AddRange(input.BaseLines(s));
            }
            output.Add("=======");
            output.AddRange(input.SideLines(s, Side.Incoming));
            output.Add(">>>>>>> " + incomingLabel);
        }
    }
}
