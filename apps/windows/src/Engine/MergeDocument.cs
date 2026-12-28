using System;
using System.Collections.Generic;
using System.Linq;

namespace Conflictz.Engine
{
    public struct TextPos : IComparable<TextPos>, IEquatable<TextPos>
    {
        public int Line, Column;
        public TextPos(int line, int column) { Line = line; Column = column; }
        public int CompareTo(TextPos other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);
        public bool Equals(TextPos other) => Line == other.Line && Column == other.Column;
        public override bool Equals(object other) => other is TextPos pos && Equals(pos);
        public override int GetHashCode() => Line * 397 ^ Column;
        public static bool operator <(TextPos a, TextPos b) => a.CompareTo(b) < 0;
        public static bool operator >(TextPos a, TextPos b) => a.CompareTo(b) > 0;
        public static bool operator ==(TextPos a, TextPos b) => a.Equals(b);
        public static bool operator !=(TextPos a, TextPos b) => !a.Equals(b);
        public override string ToString() => $"{Line}:{Column}";
    }

    /// <summary>
    /// The editable result. Text and conflict state change together in one step,
    /// so undo and redo always restore both.
    ///
    /// Unresolved conflicts hold no lines here; markers only exist in the file
    /// that gets written (see <see cref="Export"/>).
    /// </summary>
    public sealed class MergeDocument
    {
        struct Patch { public int Start; public string[] Removed, Inserted; }

        sealed class Step
        {
            public List<Patch> Patches = new List<Patch>();
            public Segment[] Before, After;
            public TextPos CaretBefore, CaretAfter;
            public bool Typing;
        }

        readonly List<string> lines = new List<string>();
        readonly List<Step> undo = new List<Step>();
        readonly List<Step> redo = new List<Step>();
        Step savedAt;
        bool savedLost;
        int[] starts;

        public MergeInput Input { get; }
        public Segment[] Segments { get; private set; }
        public IReadOnlyList<string> Lines => lines;

        /// <summary>Where the caret belongs after the last edit, undo or redo.</summary>
        public TextPos Caret { get; private set; }

        /// <summary>First result line whose text may differ from before the last change.</summary>
        public int FirstChangedLine { get; private set; }

        public event Action Changed;

        public MergeDocument(MergeInput input)
        {
            Input = input;
            foreach (var s in input.Segments)
                lines.AddRange(s.Kind == SegmentKind.Stable ? input.BaseLines(s) : input.LinesFor(s, s.Choice));
            SetSegments(input.Segments);
        }

        // ---- Queries ----

        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;
        public bool Dirty => savedLost || (undo.Count > 0 ? undo[undo.Count - 1] : null) != savedAt;
        public int ConflictCount => Segments.Count(s => s.IsConflict);
        public int UnresolvedCount => Segments.Count(s => s.IsUnresolved);
        public int ResultStart(int segment) => starts[segment];

        public int IndexOf(int id)
        {
            for (int i = 0; i < Segments.Length; i++) if (Segments[i].Id == id) return i;
            return -1;
        }

        /// <summary>Segment owning a result line. Past the end it is the last one that has lines.</summary>
        public int SegmentAt(int line)
        {
            int lo = 0, hi = Segments.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (starts[mid] <= line) lo = mid; else hi = mid - 1;
            }
            while (lo > 0 && Segments[lo].ResultCount == 0) lo--;
            return lo;
        }

        public string[] ResultLines(int segment) => lines.GetRange(starts[segment], Segments[segment].ResultCount).ToArray();

        // ---- Resolving ----

        public void Resolve(int id, Choice choice) => Apply(new[] { new KeyValuePair<int, Choice>(id, choice) });

        /// <summary>Checkbox semantics: taking a second side adds it below, untaking gives it back.</summary>
        public static Choice Toggled(Segment s, Side side)
        {
            var own = side == Side.Current ? Choice.Current : Choice.Incoming;
            if (s.Change != ChangeKind.Conflict) return s.Choice == own || (s.Change == ChangeKind.Same && s.Takes(side)) ? Choice.Base : own;
            switch (s.Choice)
            {
                case Choice.Current: return side == Side.Current ? Choice.Unresolved : Choice.CurrentIncoming;
                case Choice.Incoming: return side == Side.Incoming ? Choice.Unresolved : Choice.IncomingCurrent;
                case Choice.CurrentIncoming:
                case Choice.IncomingCurrent:
                case Choice.Combined: return side == Side.Current ? Choice.Incoming : Choice.Current;
                default: return own;
            }
        }

        /// <summary>Applies several choices as a single undo step.</summary>
        public bool Apply(IEnumerable<KeyValuePair<int, Choice>> choices)
        {
            var step = Begin();
            var segments = (Segment[])Segments.Clone();
            foreach (var pair in choices)
            {
                int index = Array.FindIndex(segments, s => s.Id == pair.Key);
                if (index < 0 || pair.Key < 0) continue;
                var s = segments[index];
                if (s.Choice == pair.Value && s.Choice != Choice.Edited) continue;
                int start = 0;
                for (int i = 0; i < index; i++) start += segments[i].ResultCount;
                var content = Input.LinesFor(s, pair.Value);
                Splice(step, start, s.ResultCount, content);
                segments[index] = s.With(content.Length, pair.Value);
                step.CaretAfter = new TextPos(start, 0);
            }
            if (ReferenceEquals(step.Before, segments) || Same(step.Before, segments)) return false;
            KeepOneLine(step, segments);
            Commit(step, segments);
            return true;
        }

        /// <summary>Hands an unresolved conflict over to the keyboard, seeded with both versions.</summary>
        public void EditByHand(int id)
        {
            int index = IndexOf(id);
            if (index < 0 || !Segments[index].IsUnresolved) return;
            var step = Begin();
            var segments = (Segment[])Segments.Clone();
            var content = Input.LinesFor(segments[index], Choice.CurrentIncoming);
            if (content.Length == 0) content = new[] { "" };
            Splice(step, starts[index], 0, content);
            segments[index] = segments[index].With(content.Length, Choice.Edited);
            step.CaretAfter = new TextPos(starts[index], 0);
            Commit(step, segments);
        }

        static bool Same(Segment[] a, Segment[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!ReferenceEquals(a[i], b[i])) return false;
            return true;
        }

        // ---- Editing ----

        public string TextIn(TextPos from, TextPos to)
        {
            if (from > to) { var swap = from; from = to; to = swap; }
            if (lines.Count == 0) return "";
            if (from.Line == to.Line) return lines[from.Line].Substring(from.Column, to.Column - from.Column);
            var parts = new List<string> { lines[from.Line].Substring(from.Column) };
            for (int i = from.Line + 1; i < to.Line; i++) parts.Add(lines[i]);
            parts.Add(lines[to.Line].Substring(0, to.Column));
            return string.Join("\n", parts);
        }

        /// <summary>Replaces a text range; <paramref name="typing"/> lets consecutive keystrokes undo together.</summary>
        public void Replace(TextPos from, TextPos to, string text, bool typing = false)
        {
            if (from > to) { var swap = from; from = to; to = swap; }
            var before = to;
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            if (from == to && text.Length == 0) return;

            string head = lines.Count == 0 ? "" : lines[from.Line].Substring(0, from.Column);
            string tail = lines.Count == 0 ? "" : lines[to.Line].Substring(to.Column);
            var inserted = (head + text + tail).Split('\n');
            var caret = new TextPos(from.Line + inserted.Length - 1, inserted[inserted.Length - 1].Length - tail.Length);
            ReplaceLines(from.Line, lines.Count == 0 ? 0 : to.Line - from.Line + 1, inserted, before, caret, typing);
        }

        public void ReplaceLines(int start, int count, string[] content, TextPos caretBefore, TextPos caretAfter, bool typing = false)
        {
            // Lines that end up identical were not edited, so they keep their provenance.
            int head = 0, tail = 0, limit = Math.Min(count, content.Length);
            while (head < limit && lines[start + head] == content[head]) head++;
            while (tail < limit - head && lines[start + count - 1 - tail] == content[content.Length - 1 - tail]) tail++;
            int at = start + head, removed = count - head - tail;
            var inserted = content.Skip(head).Take(content.Length - head - tail).ToArray();
            if (removed == 0 && inserted.Length == 0)
            {
                // Same text typed over itself: nothing to undo, but the caret still moved.
                Caret = caretAfter;
                FirstChangedLine = start;
                Changed?.Invoke();
                return;
            }

            var step = Begin();
            step.CaretBefore = caretBefore;
            step.CaretAfter = caretAfter;
            step.Typing = typing && removed == 1 && inserted.Length == 1;
            var segments = Reassign(at, removed, inserted.Length, start);
            Splice(step, at, removed, inserted);
            Commit(step, Tidy(segments));
        }

        /// <summary>Works out which segments own an edited stretch: changes become "edited", stable text becomes manual.</summary>
        List<Segment> Reassign(int at, int removed, int inserted, int caretLine)
        {
            var result = new List<Segment>(Segments.Length + 2);
            int owner = removed > 0 ? -1 : InsertionOwner(at, caretLine);
            bool placed = false;
            for (int i = 0; i < Segments.Length; i++)
            {
                var s = Segments[i];
                int start = starts[i], end = start + s.ResultCount;
                int from = Math.Max(start, at), to = Math.Min(end, at + removed);
                int cut = Math.Max(0, to - from);
                if (cut == 0 && i != owner) { result.Add(s); continue; }

                int add = placed ? 0 : inserted;
                placed = true;
                if (s.Kind != SegmentKind.Stable)
                {
                    result.Add(s.With(s.ResultCount - cut + add, Choice.Edited));
                    continue;
                }
                int offset = (cut > 0 ? from : at) - start;
                if (offset > 0) result.Add(s.Slice(0, offset, SegmentKind.Stable, offset));
                result.Add(s.Slice(offset, cut, SegmentKind.Manual, add));
                int rest = s.ResultCount - offset - cut;
                if (rest > 0) result.Add(s.Slice(offset + cut, rest, SegmentKind.Stable, rest));
            }
            return result;
        }

        /// <summary>
        /// New lines belong with the line being edited: the one they follow, or the one they
        /// push down when typed at its start. That also settles on which side of an open
        /// conflict they land, since the conflict itself has no lines.
        /// </summary>
        int InsertionOwner(int at, int caretLine)
        {
            if (lines.Count > 0) return SegmentAt(at > caretLine ? at - 1 : Math.Min(at, lines.Count - 1));
            // Everything is empty: hand the text to something that is not an open conflict, if possible.
            return Math.Max(0, Array.FindIndex(Segments, s => !s.IsUnresolved));
        }

        /// <summary>Joining these two neighbouring lines would drag text across an undecided conflict.</summary>
        public bool OpenConflictBetween(int upper, int lower)
        {
            for (int i = SegmentAt(upper) + 1, last = SegmentAt(lower); i < last; i++) if (Segments[i].IsUnresolved) return true;
            return false;
        }

        /// <summary>Lines that look like markers but came from neither side: leftovers of a broken conflict block.</summary>
        public int FindStrayMarker(ICollection<string> expected)
        {
            for (int i = 0; i < lines.Count; i++) if (Markers.IsMarker(lines[i]) && !expected.Contains(lines[i])) return i;
            return -1;
        }

        /// <summary>
        /// Makes the result one side's file, dropping automatic merges and typed text alike.
        /// <paramref name="exact"/> is that file when the input was rebuilt from markers and
        /// already has pieces of the other side.
        /// </summary>
        public void TakeWhole(Side side, string[] exact = null)
        {
            var step = Begin();
            var segments = (Segment[])Segments.Clone();
            int start = 0;
            for (int i = 0; i < segments.Length; i++)
            {
                var s = segments[i];
                if (s.Kind == SegmentKind.Manual)
                {
                    Splice(step, start, s.ResultCount, Input.BaseLines(s));
                    segments[i] = s.Slice(0, s.BaseCount, SegmentKind.Stable, s.BaseCount);
                }
                else if (s.Kind == SegmentKind.Change)
                {
                    var choice = s.Change == ChangeKind.Same ? Choice.Current : !s.Touches(side) ? Choice.Base : side == Side.Current ? Choice.Current : Choice.Incoming;
                    if (s.Choice != choice)
                    {
                        var content = Input.LinesFor(s, choice);
                        Splice(step, start, s.ResultCount, content);
                        segments[i] = s.With(content.Length, choice);
                    }
                }
                start += segments[i].ResultCount;
            }
            KeepOneLine(step, segments);
            SetSegments(Tidy(segments.ToList()));
            if (exact != null)
                foreach (var hunk in Enumerable.Reverse(LineDiff.Compute(lines.ToArray(), exact)))
                {
                    int removed = hunk.AEnd - hunk.AStart;
                    var inserted = exact.Skip(hunk.BStart).Take(hunk.BEnd - hunk.BStart).ToArray();
                    var next = Reassign(hunk.AStart, removed, inserted.Length, hunk.AStart);
                    Splice(step, hunk.AStart, removed, inserted);
                    SetSegments(Tidy(next));
                }
            if (step.Patches.Count == 0 && Same(step.Before, Segments)) { SetSegments(step.Before); return; }
            step.CaretAfter = default;
            Commit(step, Segments);
        }

        /// <summary>Joins neighbouring pieces and recognises edits that went back to a known version.</summary>
        Segment[] Tidy(List<Segment> source)
        {
            var result = new List<Segment>(source.Count);
            int start = 0;
            foreach (var item in source)
            {
                var s = item;
                if (result.Count > 0)
                {
                    var last = result[result.Count - 1];
                    if (last.Kind == s.Kind && s.Kind == SegmentKind.Manual)
                    {
                        start -= last.ResultCount;
                        result.RemoveAt(result.Count - 1);
                        s = last.Slice(0, last.BaseCount + s.BaseCount, SegmentKind.Manual, last.ResultCount + s.ResultCount);
                    }
                }
                if (s.Kind == SegmentKind.Manual && Matches(start, s.ResultCount, Input.Base, s.BaseStart, s.BaseCount))
                {
                    if (s.BaseCount == 0) continue;
                    s = s.Slice(0, s.BaseCount, SegmentKind.Stable, s.BaseCount);
                }
                else if (s.Kind == SegmentKind.Change && s.Choice == Choice.Edited) s = Recognise(s, start);
                if (s.Kind == SegmentKind.Stable && result.Count > 0 && result[result.Count - 1].Kind == SegmentKind.Stable)
                {
                    var last = result[result.Count - 1];
                    result[result.Count - 1] = last.Slice(0, last.BaseCount + s.BaseCount, SegmentKind.Stable, last.BaseCount + s.BaseCount);
                }
                else result.Add(s);
                start += s.ResultCount;
            }
            return result.ToArray();
        }

        Segment Recognise(Segment s, int start)
        {
            if (Matches(start, s.ResultCount, Input.Current, s.CurrentStart, s.CurrentCount)) return s.With(choice: Choice.Current);
            if (Matches(start, s.ResultCount, Input.Incoming, s.IncomingStart, s.IncomingCount)) return s.With(choice: Choice.Incoming);
            return s;
        }

        bool Matches(int start, int count, string[] other, int otherStart, int otherCount)
        {
            if (count != otherCount) return false;
            for (int i = 0; i < count; i++) if (lines[start + i] != other[otherStart + i]) return false;
            return true;
        }

        // ---- History ----

        Step Begin() => new Step { Before = Segments, CaretBefore = Caret };

        void Splice(Step step, int start, int count, string[] content)
        {
            step.Patches.Add(new Patch { Start = start, Removed = lines.GetRange(start, count).ToArray(), Inserted = content });
            lines.RemoveRange(start, count);
            lines.InsertRange(start, content);
        }

        /// <summary>Taking "nothing" everywhere would leave a document with no line for the caret to stand on.</summary>
        void KeepOneLine(Step step, Segment[] segments)
        {
            if (lines.Count > 0 || segments.Any(s => s.IsUnresolved)) return;
            Splice(step, 0, 0, new[] { "" });
            int last = segments.Length - 1;
            segments[last] = segments[last].With(1);
        }

        void Commit(Step step, Segment[] segments)
        {
            step.After = segments;
            FirstChangedLine = step.Patches.Count == 0 ? 0 : step.Patches.Min(p => p.Start);
            if (redo.Contains(savedAt)) savedLost = true;
            redo.Clear();

            var last = undo.Count > 0 ? undo[undo.Count - 1] : null;
            if (step.Typing && last != null && last.Typing && last != savedAt && last.CaretAfter == step.CaretBefore &&
                last.Patches[0].Start == step.Patches[0].Start)
            {
                var patch = last.Patches[0];
                patch.Inserted = step.Patches[0].Inserted;
                last.Patches[0] = patch;
                last.After = step.After;
                last.CaretAfter = step.CaretAfter;
            }
            else undo.Add(step);
            Caret = step.CaretAfter;
            SetSegments(segments);
            Changed?.Invoke();
        }

        void SetSegments(Segment[] segments)
        {
            Segments = segments;
            starts = new int[segments.Length + 1];
            for (int i = 0; i < segments.Length; i++) starts[i + 1] = starts[i] + segments[i].ResultCount;
        }

        /// <summary>Stops the next keystroke from joining the previous undo step (caret moved, focus lost).</summary>
        public void BreakTyping()
        {
            if (undo.Count > 0) undo[undo.Count - 1].Typing = false;
        }

        public bool Undo()
        {
            if (undo.Count == 0) return false;
            var step = Pop(undo);
            FirstChangedLine = int.MaxValue;
            for (int i = step.Patches.Count - 1; i >= 0; i--)
            {
                var patch = step.Patches[i];
                lines.RemoveRange(patch.Start, patch.Inserted.Length);
                lines.InsertRange(patch.Start, patch.Removed);
                FirstChangedLine = Math.Min(FirstChangedLine, patch.Start);
            }
            redo.Add(step);
            Caret = step.CaretBefore;
            SetSegments(step.Before);
            Changed?.Invoke();
            return true;
        }

        public bool Redo()
        {
            if (redo.Count == 0) return false;
            var step = Pop(redo);
            FirstChangedLine = int.MaxValue;
            foreach (var patch in step.Patches)
            {
                lines.RemoveRange(patch.Start, patch.Removed.Length);
                lines.InsertRange(patch.Start, patch.Inserted);
                FirstChangedLine = Math.Min(FirstChangedLine, patch.Start);
            }
            undo.Add(step);
            Caret = step.CaretAfter;
            SetSegments(step.After);
            Changed?.Invoke();
            return true;
        }

        static Step Pop(List<Step> list)
        {
            var step = list[list.Count - 1];
            list.RemoveAt(list.Count - 1);
            return step;
        }

        public void MarkSaved()
        {
            savedAt = undo.Count > 0 ? undo[undo.Count - 1] : null;
            savedLost = false;
            BreakTyping();
        }

        // ---- Output ----

        /// <summary>The text to write: the result, with git markers standing in for what is still open.</summary>
        public string Export(string currentLabel, string incomingLabel)
        {
            var output = new List<string>(lines.Count + 16);
            for (int i = 0; i < Segments.Length; i++)
            {
                if (Segments[i].IsUnresolved) Markers.Write(output, Input, Segments[i], currentLabel, incomingLabel);
                else for (int k = starts[i]; k < starts[i + 1]; k++) output.Add(lines[k]);
            }
            return string.Join("\n", output);
        }
    }
}
