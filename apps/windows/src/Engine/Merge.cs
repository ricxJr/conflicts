using System;
using System.Collections.Generic;
using System.Linq;

namespace Conflictz.Engine
{
    public enum Side { Current, Incoming }

    public enum SegmentKind
    {
        /// <summary>Same lines in all inputs.</summary>
        Stable,
        /// <summary>Something the merge had to look at.</summary>
        Change,
        /// <summary>Stable lines the person rewrote in the result.</summary>
        Manual
    }

    public enum ChangeKind { CurrentOnly, IncomingOnly, Same, Conflict }

    /// <summary>What a change currently contributes to the result.</summary>
    public enum Choice { Unresolved, Current, Incoming, CurrentIncoming, IncomingCurrent, Base, Combined, Edited }

    public enum SuggestionKind { None, OnlyWhitespace, CurrentOnlyWhitespace, IncomingOnlyWhitespace, Combine }

    /// <summary>
    /// A run of lines tracked across base, current, incoming and result.
    /// Immutable: every edit swaps in new instances, which is what makes undo exact.
    /// </summary>
    public sealed class Segment
    {
        /// <summary>Stable identity of a change across edits; -1 for the rest.</summary>
        public int Id = -1;
        public SegmentKind Kind;
        public ChangeKind Change;
        public int BaseStart, BaseCount, CurrentStart, CurrentCount, IncomingStart, IncomingCount;
        public int ResultCount;
        public Choice Choice;
        public SuggestionKind Suggestion;
        /// <summary>Lines the suggestion would produce (null when there is none).</summary>
        public string[] Suggested;

        public bool IsConflict => Kind == SegmentKind.Change && Change == ChangeKind.Conflict;
        public bool IsUnresolved => IsConflict && Choice == Choice.Unresolved;

        public Segment With(int? resultCount = null, Choice? choice = null)
        {
            var copy = (Segment)MemberwiseClone();
            if (resultCount.HasValue) copy.ResultCount = resultCount.Value;
            if (choice.HasValue) copy.Choice = choice.Value;
            return copy;
        }

        /// <summary>Lines [from, from+count) of a stable segment as a segment of their own.</summary>
        public Segment Slice(int from, int count, SegmentKind kind, int resultCount) => new Segment
        {
            Kind = kind,
            BaseStart = BaseStart + from, BaseCount = count,
            CurrentStart = CurrentStart + from, CurrentCount = count,
            IncomingStart = IncomingStart + from, IncomingCount = count,
            ResultCount = resultCount,
            Choice = kind == SegmentKind.Manual ? Choice.Edited : Choice.Base,
        };

        public int Start(Side side) => side == Side.Current ? CurrentStart : IncomingStart;
        public int Count(Side side) => side == Side.Current ? CurrentCount : IncomingCount;

        /// <summary>Whether this side differs from the base here, i.e. there is something to take from it.</summary>
        public bool Touches(Side side)
        {
            if (Kind != SegmentKind.Change) return false;
            if (Change == ChangeKind.CurrentOnly) return side == Side.Current;
            if (Change == ChangeKind.IncomingOnly) return side == Side.Incoming;
            return true;
        }

        /// <summary>Whether the result currently includes this side's version.</summary>
        public bool Takes(Side side)
        {
            if (Kind != SegmentKind.Change) return false;
            switch (Choice)
            {
                case Choice.Current: return side == Side.Current || Change == ChangeKind.Same;
                case Choice.Incoming: return side == Side.Incoming || Change == ChangeKind.Same;
                case Choice.CurrentIncoming:
                case Choice.IncomingCurrent:
                case Choice.Combined: return true;
                default: return false;
            }
        }
    }

    /// <summary>The three inputs split into lines, plus the segments that relate them.</summary>
    public sealed class MergeInput
    {
        public string[] Base, Current, Incoming;
        /// <summary>False when git has no common ancestor (both sides created the file).</summary>
        public bool HasBase;
        /// <summary>The file came with diff3 markers, so open conflicts are written back the same way.</summary>
        public bool MarkersShowBase;
        public int MarkerSize = 7;
        public Segment[] Segments;

        public string[] BaseLines(Segment s) => Slice(Base, s.BaseStart, s.BaseCount);
        public string[] SideLines(Segment s, Side side) =>
            side == Side.Current ? Slice(Current, s.CurrentStart, s.CurrentCount) : Slice(Incoming, s.IncomingStart, s.IncomingCount);

        static string[] Slice(string[] source, int start, int count)
        {
            var result = new string[count];
            Array.Copy(source, start, result, 0, count);
            return result;
        }

        /// <summary>Lines a change contributes for a choice. Unresolved contributes nothing: the editor shows a card instead.</summary>
        public string[] LinesFor(Segment s, Choice choice)
        {
            switch (choice)
            {
                case Choice.Current: return SideLines(s, Side.Current);
                case Choice.Incoming: return SideLines(s, Side.Incoming);
                case Choice.CurrentIncoming: return SideLines(s, Side.Current).Concat(SideLines(s, Side.Incoming)).ToArray();
                case Choice.IncomingCurrent: return SideLines(s, Side.Incoming).Concat(SideLines(s, Side.Current)).ToArray();
                case Choice.Base: return BaseLines(s);
                case Choice.Combined: return s.Suggested ?? new string[0];
                default: return new string[0];
            }
        }
    }

    public static class Merger
    {
        /// <summary>
        /// Lines keep the final empty one that a trailing newline produces, so
        /// joining with "\n" always gives the text back byte for byte and a
        /// changed end of file merges like any other line.
        /// </summary>
        public static string[] SplitLines(string text) => text.Split('\n');

        public static MergeInput Analyze(string baseText, string currentText, string incomingText)
        {
            var input = new MergeInput
            {
                HasBase = baseText != null,
                Base = SplitLines(baseText ?? ""),
                Current = SplitLines(currentText),
                Incoming = SplitLines(incomingText),
            };
            var fromCurrent = LineDiff.Compute(input.Base, input.Current);
            var fromIncoming = LineDiff.Compute(input.Base, input.Incoming);

            var segments = new List<Segment>();
            int b = 0, c = 0, i = 0, x = 0, y = 0;
            while (x < fromCurrent.Count || y < fromIncoming.Count)
            {
                int start = Math.Min(
                    x < fromCurrent.Count ? fromCurrent[x].AStart : int.MaxValue,
                    y < fromIncoming.Count ? fromIncoming[y].AStart : int.MaxValue);
                if (start > b) segments.Add(Stable(b, c, i, start - b));
                c += start - b; i += start - b; b = start;

                // Like git, changes that touch without an unchanged line in between belong together.
                int end = start, currentDelta = 0, incomingDelta = 0;
                bool byCurrent = false, byIncoming = false;
                for (bool grew = true; grew;)
                {
                    grew = false;
                    while (x < fromCurrent.Count && fromCurrent[x].AStart <= end)
                    {
                        var hunk = fromCurrent[x++];
                        currentDelta += (hunk.BEnd - hunk.BStart) - (hunk.AEnd - hunk.AStart);
                        end = Math.Max(end, hunk.AEnd);
                        byCurrent = grew = true;
                    }
                    while (y < fromIncoming.Count && fromIncoming[y].AStart <= end)
                    {
                        var hunk = fromIncoming[y++];
                        incomingDelta += (hunk.BEnd - hunk.BStart) - (hunk.AEnd - hunk.AStart);
                        end = Math.Max(end, hunk.AEnd);
                        byIncoming = grew = true;
                    }
                }

                var change = new Segment
                {
                    Kind = SegmentKind.Change,
                    BaseStart = b, BaseCount = end - b,
                    CurrentStart = c, CurrentCount = end - b + currentDelta,
                    IncomingStart = i, IncomingCount = end - b + incomingDelta,
                };
                b = end; c += change.CurrentCount; i += change.IncomingCount;

                if (!byIncoming) segments.Add(Settle(change, ChangeKind.CurrentOnly, Choice.Current));
                else if (!byCurrent) segments.Add(Settle(change, ChangeKind.IncomingOnly, Choice.Incoming));
                else AddOverlap(segments, input, change);
            }
            if (b < input.Base.Length) segments.Add(Stable(b, c, i, input.Base.Length - b));
            return Finish(input, segments);
        }

        static MergeInput Finish(MergeInput input, List<Segment> segments)
        {
            int id = 0;
            foreach (var segment in segments)
                if (segment.Kind == SegmentKind.Change) segment.Id = id++;
            input.Segments = segments.ToArray();
            return input;
        }

        /// <summary>
        /// Continues from a file with markers. Text outside the blocks is settled and every
        /// block is an open conflict, whatever its sides look like: git (or a person) left it
        /// there to be decided. The original versions, when known, only help to read it.
        /// </summary>
        public static MergeInput FromMarkers(IList<string> lines, string baseText, string currentText, string incomingText)
        {
            Func<Side, string[], string, string, int> fit = null;
            if (currentText != null && incomingText != null)
            {
                string c = "\n" + currentText + "\n", i = "\n" + incomingText + "\n";
                fit = (side, part, before, after) =>
                {
                    string text = side == Side.Current ? c : i, own = "\n" + string.Concat(part.Select(l => l + "\n"));
                    if (!text.Contains(own)) return 0;
                    // Matching together with its neighbours tells apart readings that would both do on their own.
                    return 1 + (before == null ? (text.StartsWith(own) ? 1 : 0) : text.Contains("\n" + before + own) ? 1 : 0) + (after == null ? (text.EndsWith(own) ? 1 : 0) : text.Contains(own + after + "\n") ? 1 : 0);
                };
            }
            var blocks = Markers.Find(lines, fit);
            var current = new List<string>();
            var incoming = new List<string>();
            var spots = new List<Segment>();
            int at = 0;
            foreach (var block in blocks)
            {
                for (; at < block.Open; at++) { current.Add(lines[at]); incoming.Add(lines[at]); }
                var a = Markers.CurrentPart(lines, block);
                var b = Markers.IncomingPart(lines, block);
                spots.Add(new Segment { Kind = SegmentKind.Change, CurrentStart = current.Count, CurrentCount = a.Length, IncomingStart = incoming.Count, IncomingCount = b.Length });
                current.AddRange(a);
                incoming.AddRange(b);
                at = block.Close + 1;
            }
            // Git ends the last block with a newline even when a side had none at the end of the file.
            bool closes = blocks.Count > 0 && at == lines.Count - 1 && lines[at].Length == 0;
            for (; at < lines.Count; at++) { current.Add(lines[at]); incoming.Add(lines[at]); }
            if (closes)
            {
                var last = spots[spots.Count - 1];
                bool noneInCurrent = currentText != null && !currentText.EndsWith("\n") && last.CurrentCount > 0, noneInIncoming = incomingText != null && !incomingText.EndsWith("\n") && last.IncomingCount > 0;
                if (noneInCurrent || noneInIncoming)
                {
                    // The final empty line stops being common text and goes to the side that has it.
                    if (noneInCurrent) current.RemoveAt(current.Count - 1); else last.CurrentCount++;
                    if (noneInIncoming) incoming.RemoveAt(incoming.Count - 1); else last.IncomingCount++;
                }
            }

            var input = new MergeInput { Current = current.ToArray(), Incoming = incoming.ToArray(), HasBase = baseText != null || blocks.Any(b => b.Bar >= 0) };
            var fromFile = blocks.Select(b => Markers.BasePart(lines, b)).ToList();
            var fromBase = baseText == null ? null : BaseOf(SplitLines(baseText), input, spots);
            var original = new List<string>();
            var segments = new List<Segment>();
            int ci = 0, ii = 0;
            for (int n = 0; n <= spots.Count; n++)
            {
                int end = n < spots.Count ? spots[n].CurrentStart : input.Current.Length;
                if (end > ci) segments.Add(Stable(original.Count, ci, ii, end - ci));
                for (int k = ci; k < end; k++) original.Add(input.Current[k]);
                if (n == spots.Count) break;
                var spot = spots[n];
                var part = fromFile[n] ?? fromBase?[n] ?? new string[0];
                spot.BaseStart = original.Count;
                spot.BaseCount = part.Length;
                original.AddRange(part);
                ci = spot.CurrentStart + spot.CurrentCount;
                ii = spot.IncomingStart + spot.IncomingCount;
                input.Base = original.ToArray();
                AddOverlap(segments, input, spot);
            }
            input.Base = original.ToArray();
            return Finish(input, segments);
        }

        /// <summary>Base lines behind each block, where both sides agree on which ones they are.</summary>
        static List<string[]> BaseOf(string[] original, MergeInput input, List<Segment> spots)
        {
            var viaCurrent = LineDiff.Compute(original, input.Current);
            var viaIncoming = LineDiff.Compute(original, input.Incoming);
            var result = new List<string[]>();
            foreach (var spot in spots)
            {
                int from = Map(viaCurrent, spot.CurrentStart - 1), to = Map(viaCurrent, spot.CurrentStart + spot.CurrentCount);
                bool atStart = spot.CurrentStart == 0, atEnd = spot.CurrentStart + spot.CurrentCount == input.Current.Length;
                int otherFrom = Map(viaIncoming, spot.IncomingStart - 1), otherTo = Map(viaIncoming, spot.IncomingStart + spot.IncomingCount);
                from = atStart ? 0 : from == otherFrom && from >= 0 ? from + 1 : -1;
                to = atEnd ? original.Length : to == otherTo ? to : -1;
                result.Add(from >= 0 && to >= from ? original.Skip(from).Take(to - from).ToArray() : null);
            }
            return result;
        }

        /// <summary>Base line that a line of the side came from unchanged, or -1.</summary>
        static int Map(List<Hunk> hunks, int line)
        {
            int delta = 0;
            foreach (var hunk in hunks)
            {
                if (line < hunk.BStart) break;
                if (line < hunk.BEnd) return -1;
                delta = hunk.AEnd - hunk.BEnd;
            }
            return line < 0 ? -1 : line + delta;
        }

        static Segment Stable(int b, int c, int i, int count) => new Segment
        {
            Kind = SegmentKind.Stable,
            BaseStart = b, BaseCount = count, CurrentStart = c, CurrentCount = count, IncomingStart = i, IncomingCount = count,
            ResultCount = count, Choice = Choice.Base,
        };

        static Segment Settle(Segment change, ChangeKind kind, Choice choice)
        {
            change.Change = kind;
            change.Choice = choice;
            change.ResultCount = choice == Choice.Incoming ? change.IncomingCount : change.CurrentCount;
            return change;
        }

        /// <summary>Both sides changed this area: peel off what they agree on, keep the rest as the conflict.</summary>
        static void AddOverlap(List<Segment> segments, MergeInput input, Segment change)
        {
            int head = 0, tail = 0, limit = Math.Min(change.CurrentCount, change.IncomingCount);
            while (head < limit && input.Current[change.CurrentStart + head] == input.Incoming[change.IncomingStart + head]) head++;
            if (head == change.CurrentCount && head == change.IncomingCount)
            {
                segments.Add(Settle(change, ChangeKind.Same, Choice.Current));
                return;
            }
            while (tail < limit - head &&
                   input.Current[change.CurrentStart + change.CurrentCount - 1 - tail] == input.Incoming[change.IncomingStart + change.IncomingCount - 1 - tail]) tail++;

            if (head > 0) segments.Add(Agreed(change.BaseStart, change.CurrentStart, change.IncomingStart, head));
            var conflict = new Segment
            {
                Kind = SegmentKind.Change, Change = ChangeKind.Conflict, Choice = Choice.Unresolved,
                BaseStart = change.BaseStart, BaseCount = change.BaseCount,
                CurrentStart = change.CurrentStart + head, CurrentCount = change.CurrentCount - head - tail,
                IncomingStart = change.IncomingStart + head, IncomingCount = change.IncomingCount - head - tail,
            };
            Suggest(input, conflict);
            segments.Add(conflict);
            if (tail > 0)
                segments.Add(Agreed(change.BaseStart + change.BaseCount,
                    change.CurrentStart + change.CurrentCount - tail, change.IncomingStart + change.IncomingCount - tail, tail));
        }

        static Segment Agreed(int b, int c, int i, int count) => new Segment
        {
            Kind = SegmentKind.Change, Change = ChangeKind.Same, Choice = Choice.Current,
            BaseStart = b, BaseCount = 0, CurrentStart = c, CurrentCount = count, IncomingStart = i, IncomingCount = count,
            ResultCount = count,
        };

        /// <summary>Finds an answer that is safe to offer in one click. Never applied without the person asking.</summary>
        static void Suggest(MergeInput input, Segment conflict)
        {
            var o = input.BaseLines(conflict);
            var a = input.SideLines(conflict, Side.Current);
            var b = input.SideLines(conflict, Side.Incoming);
            if (SameIgnoringWhitespace(a, b)) { conflict.Suggestion = SuggestionKind.OnlyWhitespace; conflict.Suggested = a; }
            else if (SameIgnoringWhitespace(a, o)) { conflict.Suggestion = SuggestionKind.CurrentOnlyWhitespace; conflict.Suggested = b; }
            else if (SameIgnoringWhitespace(b, o)) { conflict.Suggestion = SuggestionKind.IncomingOnlyWhitespace; conflict.Suggested = a; }
            else
            {
                var combined = WordDiff.Combine(o, a, b);
                if (combined == null) return;
                conflict.Suggestion = SuggestionKind.Combine;
                conflict.Suggested = combined;
            }
        }

        static bool SameIgnoringWhitespace(string[] a, string[] b) => a.Length > 0 && b.Length > 0 && Squeeze(a) == Squeeze(b);

        static string Squeeze(string[] lines)
        {
            var text = new System.Text.StringBuilder();
            foreach (var line in lines)
                foreach (char ch in line)
                    if (!char.IsWhiteSpace(ch)) text.Append(ch);
            return text.ToString();
        }
    }
}
