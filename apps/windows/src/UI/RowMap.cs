using System;
using System.Collections.Generic;
using Conflictz.Engine;

namespace Conflictz.UI
{
    public enum Role { Current, Base, Result, Incoming }

    public enum RowKind
    {
        Line,
        /// <summary>A base line this side removed, shown inline.</summary>
        Removed,
        /// <summary>Nothing here: another panel has more lines at this point.</summary>
        Filler,
        /// <summary>Room for the "choose a side" card of an open conflict.</summary>
        Card,
        /// <summary>Stands for a run of hidden unchanged lines.</summary>
        Fold
    }

    public struct Row
    {
        public RowKind Kind;
        public int Segment;
        /// <summary>Line in the panel's own text (base text for Removed); first hidden offset for Fold.</summary>
        public int Line;
    }

    /// <summary>
    /// Gives every panel in a group the same number of rows per segment. Equal
    /// content therefore sits at equal heights and one scroll position serves all.
    /// </summary>
    public sealed class RowMap
    {
        const int Context = 3;

        readonly MergeDocument document;
        readonly bool showRemoved;
        readonly Func<Segment, int> cardRows;
        readonly int[] first;
        readonly int[] foldAt, foldCount;
        readonly Dictionary<int, Row[]> unified = new Dictionary<int, Row[]>();

        public int Rows => first[first.Length - 1];
        public int FirstRow(int segment) => first[segment];
        public int RowCount(int segment) => first[segment + 1] - first[segment];
        public int Hidden(int segment) => foldCount[segment];

        public RowMap(MergeDocument document, ICollection<Role> roles, bool showRemoved, bool onlyChanges, Func<Segment, bool> isUnfolded, Func<Segment, int> cardRows)
        {
            this.document = document;
            this.showRemoved = showRemoved;
            this.cardRows = cardRows;
            var segments = document.Segments;
            first = new int[segments.Length + 1];
            foldAt = new int[segments.Length];
            foldCount = new int[segments.Length];
            for (int i = 0; i < segments.Length; i++)
            {
                var s = segments[i];
                int rows = roles.Count > 1 ? 1 : 0;
                if (s.Kind == SegmentKind.Stable)
                {
                    rows = s.BaseCount;
                    int above = i == 0 ? 0 : Context, below = i == segments.Length - 1 ? 0 : Context;
                    int hidden = s.BaseCount - above - below;
                    if (onlyChanges && hidden > 1 && !isUnfolded(s))
                    {
                        foldAt[i] = above;
                        foldCount[i] = hidden;
                        rows = above + below + 1;
                    }
                }
                else
                {
                    foreach (var role in roles) rows = Math.Max(rows, OwnRows(role, i));
                    // Away from the card, an open conflict gets one spare row for its "use" buttons, so they never cover code.
                    if (s.IsUnresolved && !roles.Contains(Role.Result)) rows++;
                }
                first[i + 1] = first[i] + rows;
            }
        }

        /// <summary>Rows a panel fills with content of its own; the rest of the segment is filler.</summary>
        public int OwnRows(Role role, int index)
        {
            var s = document.Segments[index];
            switch (role)
            {
                case Role.Result: return s.IsUnresolved ? cardRows(s) : s.ResultCount;
                case Role.Base: return s.BaseCount;
                default:
                    var side = role == Role.Current ? Side.Current : Side.Incoming;
                    return showRemoved && s.Touches(side) ? Unified(index, side).Length : s.Count(side);
            }
        }

        /// <summary>The side's lines with the base lines it replaced shown above them.</summary>
        Row[] Unified(int index, Side side)
        {
            var s = document.Segments[index];
            int key = index * 2 + (int)side;
            if (unified.TryGetValue(key, out var rows)) return rows;
            var output = new List<Row>();
            int line = 0;
            foreach (var hunk in LineDiff.Compute(document.Input.BaseLines(s), document.Input.SideLines(s, side)))
            {
                for (; line < hunk.BStart; line++) output.Add(new Row { Kind = RowKind.Line, Segment = index, Line = s.Start(side) + line });
                for (int k = hunk.AStart; k < hunk.AEnd; k++) output.Add(new Row { Kind = RowKind.Removed, Segment = index, Line = s.BaseStart + k });
                for (; line < hunk.BEnd; line++) output.Add(new Row { Kind = RowKind.Line, Segment = index, Line = s.Start(side) + line });
            }
            for (; line < s.Count(side); line++) output.Add(new Row { Kind = RowKind.Line, Segment = index, Line = s.Start(side) + line });
            return unified[key] = output.ToArray();
        }

        public int SegmentAt(int row)
        {
            int lo = 0, hi = first.Length - 2;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (first[mid] <= row) lo = mid; else hi = mid - 1;
            }
            while (lo > 0 && RowCount(lo) == 0) lo--;
            return lo;
        }

        int LineStart(Role role, int index)
        {
            var s = document.Segments[index];
            switch (role)
            {
                case Role.Result: return document.ResultStart(index);
                case Role.Base: return s.BaseStart;
                default: return role == Role.Current ? s.CurrentStart : s.IncomingStart;
            }
        }

        public Row At(Role role, int row)
        {
            int index = SegmentAt(row), offset = row - first[index];
            var s = document.Segments[index];
            if (foldCount[index] > 0)
            {
                if (offset == foldAt[index]) return new Row { Kind = RowKind.Fold, Segment = index, Line = foldAt[index] };
                if (offset > foldAt[index]) offset += foldCount[index] - 1;
            }
            if (role == Role.Result && s.IsUnresolved) return new Row { Kind = offset < cardRows(s) ? RowKind.Card : RowKind.Filler, Segment = index, Line = offset };
            if (offset >= OwnRows(role, index)) return new Row { Kind = RowKind.Filler, Segment = index, Line = offset };
            if (showRemoved && role != Role.Result && role != Role.Base)
            {
                var side = role == Role.Current ? Side.Current : Side.Incoming;
                if (s.Touches(side)) return Unified(index, side)[offset];
            }
            return new Row { Kind = RowKind.Line, Segment = index, Line = LineStart(role, index) + offset };
        }

        /// <summary>Row showing a line of a panel's text. A hidden line answers with its fold.</summary>
        public int RowOf(Role role, int line)
        {
            int lo = 0, hi = document.Segments.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (LineStart(role, mid) <= line) lo = mid; else hi = mid - 1;
            }
            int offset = line - LineStart(role, lo);
            if (foldCount[lo] > 0 && offset >= foldAt[lo])
                return first[lo] + (offset < foldAt[lo] + foldCount[lo] ? foldAt[lo] : offset - foldCount[lo] + 1);
            var s = document.Segments[lo];
            if (showRemoved && (role == Role.Current || role == Role.Incoming))
            {
                var side = role == Role.Current ? Side.Current : Side.Incoming;
                if (s.Touches(side))
                {
                    int at = Array.FindIndex(Unified(lo, side), r => r.Kind == RowKind.Line && r.Line == line);
                    if (at >= 0) return first[lo] + at;
                }
            }
            return first[lo] + offset;
        }

        /// <summary>Index of the segment whose fold hides a line of a panel, or -1.</summary>
        public int FoldHiding(Role role, int line)
        {
            int index = SegmentAt(RowOf(role, line));
            int offset = line - LineStart(role, index);
            return foldCount[index] > 0 && offset >= foldAt[index] && offset < foldAt[index] + foldCount[index] ? index : -1;
        }
    }
}
