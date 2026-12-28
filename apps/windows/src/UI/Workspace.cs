using System;
using System.Collections.Generic;
using System.Linq;
using Conflictz.Engine;
using Conflictz.IO;

namespace Conflictz.UI
{
    /// <summary>One scroll position and row layout shared by the panels that stay aligned.</summary>
    public sealed class PaneGroup
    {
        public RowMap Map;
        public Role[] Roles;
        public double RowHeight = 18, Viewport = 400;
        public double ScrollY { get; private set; }
        public event Action Scrolled;

        public double MaxScroll => Math.Max(0, (Map.Rows + 1) * RowHeight - Viewport);

        public void ScrollTo(double y)
        {
            y = Math.Max(0, Math.Min(MaxScroll, y));
            if (Math.Abs(y - ScrollY) < 0.01) return;
            ScrollY = y;
            Scrolled?.Invoke();
        }

        public void Reveal(int firstRow, int rows, double at)
        {
            double top = firstRow * RowHeight, bottom = (firstRow + rows) * RowHeight;
            if (top >= ScrollY + RowHeight && bottom <= ScrollY + Viewport - RowHeight) return;
            ScrollTo(top - Viewport * at);
        }
    }

    /// <summary>State shared by the panels, the list and the toolbars while one file is open.</summary>
    public sealed class Workspace
    {
        public readonly Settings Settings;
        public readonly MergeDocument Document;
        public readonly string FileName;
        public readonly bool ReadOnly;
        public string CurrentName, IncomingName;
        /// <summary>Original file of each side when the panels show something else (see Session.Continues).</summary>
        public string[] WholeCurrent, WholeIncoming;

        /// <summary>Id of the change under attention, -1 when there is none.</summary>
        public int ActiveId { get; private set; } = -1;
        public PaneGroup Main = new PaneGroup();
        /// <summary>Set when the result sits above or below the sides, with rows of its own.</summary>
        public PaneGroup Docked;
        public double ScrollX { get; private set; }
        public double MaxScrollX;
        /// <summary>Width for text in the narrowest side panel.</summary>
        public double TextRoom = 400;
        public LinePainter Painter { get; private set; }
        public string Search = "";
        /// <summary>Stretches of the base the person opened. Kept as ranges because typing inside one splits its segment.</summary>
        readonly List<Span> unfolded = new List<Span>();
        readonly Dictionary<(int, Role), Span[][]> highlights = new Dictionary<(int, Role), Span[][]>();
        bool syncing;

        /// <summary>Something visible changed: repaint panels, list and toolbars.</summary>
        public event Action Updated;
        public event Action ScrolledX;
        /// <summary>The result text or a decision changed.</summary>
        public event Action Edited;

        public Workspace(Settings settings, MergeDocument document, string fileName, bool readOnly)
        {
            Settings = settings;
            Document = document;
            FileName = fileName;
            ReadOnly = readOnly;
            document.Changed += () => { Rebuild(); Edited?.Invoke(); };
        }

        public string Name(Side side) => side == Side.Current ? CurrentName : IncomingName;

        // ---- Layout ----

        /// <summary>Panels in display order, without the hidden base.</summary>
        public Role[] VisibleRoles => Settings.PanelOrder.Select(ParseRole).Where(r => r != Role.Base || Settings.ShowBase).ToArray();

        public static Role ParseRole(string name) => name == "current" ? Role.Current : name == "incoming" ? Role.Incoming : name == "base" ? Role.Base : Role.Result;

        public Side LeftSide => Array.IndexOf(VisibleRoles, Role.Current) < Array.IndexOf(VisibleRoles, Role.Incoming) ? Side.Current : Side.Incoming;
        public Side RightSide => LeftSide == Side.Current ? Side.Incoming : Side.Current;

        public void ConfigureGroups()
        {
            bool docked = Settings.ResultPosition != "columns";
            Main.Roles = VisibleRoles.Where(r => !docked || r != Role.Result).ToArray();
            if (docked && Docked == null)
            {
                Docked = new PaneGroup { Roles = new[] { Role.Result } };
                Docked.Scrolled += () => Sync(Docked, Main);
            }
            else if (!docked) Docked = null;
            Rebuild();
        }

        public void HookScrolling() => Main.Scrolled += () => { if (Docked != null) Sync(Main, Docked); };

        /// <summary>Keeps both groups looking at the same place, a third of the way down the view.</summary>
        void Sync(PaneGroup from, PaneGroup to)
        {
            if (syncing || from.Map == null || to.Map == null) return;
            syncing = true;
            // The anchor slides so that both ends of one group always meet the ends of the other.
            double progress = from.MaxScroll > 0 ? from.ScrollY / from.MaxScroll : 0;
            double row = Math.Min(from.Map.Rows - 0.001, (from.ScrollY + from.Viewport * progress) / from.RowHeight);
            int segment = from.Map.SegmentAt((int)row);
            double part = from.Map.RowCount(segment) == 0 ? 0 : (row - from.Map.FirstRow(segment)) / from.Map.RowCount(segment);
            to.ScrollTo((to.Map.FirstRow(segment) + part * to.Map.RowCount(segment)) * to.RowHeight - to.Viewport * progress);
            syncing = false;
        }

        public PaneGroup GroupOf(Role role) => role == Role.Result && Docked != null ? Docked : Main;

        public void SetPainter(LinePainter painter)
        {
            Painter = painter;
            Main.RowHeight = painter.RowHeight;
            if (Docked != null) Docked.RowHeight = painter.RowHeight;
            var input = Document.Input;
            double widest = 0;
            foreach (var lines in new IReadOnlyList<string>[] { input.Current, input.Incoming, input.Base })
                foreach (string line in lines)
                    if (line.Length * painter.CharWidth * (line.IndexOf('\t') >= 0 ? painter.TabSize : 1) > widest) widest = Math.Max(widest, Math.Min(4000, painter.Column(line, line.Length)) * painter.CharWidth);
            MaxScrollX = widest;
            Rebuild();
        }

        public void Rebuild()
        {
            if (Main.Roles == null) return;
            Main.Map = new RowMap(Document, Main.Roles, Settings.ShowRemoved, Settings.OnlyChanges, IsUnfolded, CardRows);
            if (Docked != null) Docked.Map = new RowMap(Document, Docked.Roles, false, Settings.OnlyChanges, IsUnfolded, CardRows);
            if (ActiveId >= 0 && Document.IndexOf(ActiveId) < 0) ActiveId = -1;
            Main.ScrollTo(Main.ScrollY);
            Docked?.ScrollTo(Docked.ScrollY);
            Update();
        }

        public void Update() => Updated?.Invoke();

        /// <summary>The result panel is too narrow for all the card buttons in one row.</summary>
        public bool CompactCards { get; private set; }

        public void SetCompactCards(bool compact)
        {
            if (compact == CompactCards) return;
            CompactCards = compact;
            Rebuild();
        }

        public const int PreviewLines = 4;

        public double CardHeight(Segment s)
        {
            double line = Painter?.RowHeight ?? 18, button = Math.Round(Theme.Current.UiSize * 2.3);
            double height = 8 + line + button + (CompactCards ? 6 + button : 0);
            double preview = s.Suggested == null ? 0 : 6 + Math.Min(PreviewLines, s.Suggested.Length) * line + 6;
            // With room, the preview sits beside its button; without, it gets a row where it can be read.
            if (s.Suggested != null && !CompactCards) preview = Math.Max(preview, 6 + button);
            return height + preview + 9;
        }

        /// <summary>Rows reserved for the card, with a little air around it.</summary>
        int CardRows(Segment s) => (int)Math.Ceiling((CardHeight(s) + 6) / (Painter?.RowHeight ?? 18));

        bool IsUnfolded(Segment s) => unfolded.Any(r => s.BaseStart < r.End && r.Start < s.BaseStart + s.BaseCount);

        public void Unfold(Segment s)
        {
            if (IsUnfolded(s)) return;
            unfolded.Add(new Span(s.BaseStart, s.BaseStart + s.BaseCount));
            Rebuild();
        }

        public void FoldAll() => unfolded.Clear();

        public void ScrollXTo(double x, double viewport)
        {
            x = Math.Max(0, Math.Min(Math.Max(0, MaxScrollX + 40 - viewport), x));
            if (Math.Abs(x - ScrollX) < 0.01) return;
            ScrollX = x;
            ScrolledX?.Invoke();
        }

        // ---- Navigation ----

        public void Activate(int id, bool reveal)
        {
            ActiveId = id;
            int index = Document.IndexOf(id);
            if (reveal && index >= 0)
            {
                Main.Reveal(Main.Map.FirstRow(index), Main.Map.RowCount(index), 0.25);
                Docked?.Reveal(Docked.Map.FirstRow(index), Docked.Map.RowCount(index), 0.25);
                RevealDifference(Document.Segments[index]);
            }
            Update();
        }

        /// <summary>
        /// Scrolls sideways when the difference is past the edge. Without this, two long lines
        /// that differ only at the end look identical and the conflict makes no sense.
        /// </summary>
        void RevealDifference(Segment s)
        {
            if (Painter == null) return;
            double first = double.MaxValue, last = 0;
            foreach (var side in new[] { Side.Current, Side.Incoming })
            {
                if (!s.Touches(side)) continue;
                var lines = Document.Input.SideLines(s, side);
                var spans = Highlights(s, side == Side.Current ? Role.Current : Role.Incoming, side);
                for (int i = 0; i < lines.Length; i++)
                {
                    // A line that is new as a whole is best read from its start.
                    if (spans[i] == null) { first = 0; continue; }
                    if (spans[i].Length == 0) continue;
                    first = Math.Min(first, Painter.X(lines[i], spans[i][0].Start));
                    last = Math.Max(last, Painter.X(lines[i], spans[i][spans[i].Length - 1].End));
                }
            }
            if (first == double.MaxValue) return;
            double margin = Painter.CharWidth * 4;
            // Prefer the start of the lines; move only as far as it takes to see the change.
            ScrollXTo(last <= TextRoom ? 0 : Math.Min(Math.Max(0, first - margin), last + margin - TextRoom), TextRoom);
        }

        List<Segment> Conflicts => Document.Segments.Where(s => s.IsConflict).ToList();

        /// <summary>1-based position of the active conflict, 0 when the attention is elsewhere.</summary>
        public int ActiveConflictNumber => Conflicts.FindIndex(s => s.Id == ActiveId) + 1;
        public int ConflictNumber(int id) => Conflicts.FindIndex(s => s.Id == id) + 1;

        /// <summary>
        /// Moves to a neighbouring conflict, wrapping around. While some are open,
        /// only those count: that is the work left to do.
        /// </summary>
        public void Go(int direction)
        {
            var open = Document.Segments.Where(s => s.IsUnresolved).ToList();
            var list = open.Count > 0 ? open : Conflicts;
            if (list.Count == 0) return;
            var target = direction > 0
                ? list.FirstOrDefault(s => s.Id > ActiveId) ?? list[0]
                : list.LastOrDefault(s => ActiveId >= 0 && s.Id < ActiveId) ?? list[list.Count - 1];
            Activate(target.Id, true);
        }

        public void GoToEnd(bool last)
        {
            var list = Conflicts;
            if (list.Count > 0) Activate((last ? list[list.Count - 1] : list[0]).Id, true);
        }

        // ---- Deciding ----

        Segment Active => ActiveId < 0 ? null : Document.Segments[Document.IndexOf(ActiveId)];

        public void Toggle(int id, Side side)
        {
            if (ReadOnly) return;
            var s = Document.Segments[Document.IndexOf(id)];
            if (!s.Touches(side)) return;
            Decide(id, MergeDocument.Toggled(s, side));
        }

        public void Decide(int id, Choice choice)
        {
            if (ReadOnly || id < 0) return;
            bool wasOpen = Document.Segments[Document.IndexOf(id)].IsUnresolved;
            ActiveId = id;
            Document.Resolve(id, choice);
            if (wasOpen && Settings.AutoAdvance && Document.UnresolvedCount > 0) Go(1);
            else Activate(id, true);
        }

        /// <summary>Keyboard version of clicking a side: always ends with that side alone in the result.</summary>
        public void UseSide(Side side)
        {
            var s = Active;
            if (s != null && s.Touches(side)) Decide(s.Id, s.Change == ChangeKind.Same ? Choice.Current : side == Side.Current ? Choice.Current : Choice.Incoming);
        }

        public void Use(Choice choice)
        {
            var s = Active;
            if (s == null) return;
            if (choice == Choice.Combined && s.Suggested == null) return;
            if (choice == Choice.Unresolved && !s.IsConflict) choice = s.Change == ChangeKind.IncomingOnly ? Choice.Incoming : Choice.Current;
            if ((choice == Choice.CurrentIncoming || choice == Choice.IncomingCurrent) && !s.IsConflict) return;
            Decide(s.Id, choice);
        }

        public void EditByHand(int id)
        {
            if (ReadOnly) return;
            ActiveId = id;
            Document.EditByHand(id);
        }

        public int EasyCount => Document.Segments.Count(s => s.IsUnresolved && s.Suggested != null);

        public void SolveEasy()
        {
            if (ReadOnly) return;
            Document.Apply(Document.Segments.Where(s => s.IsUnresolved && s.Suggested != null).Select(s => new KeyValuePair<int, Choice>(s.Id, Choice.Combined)).ToList());
            if (Document.UnresolvedCount > 0) Go(1);
        }

        public void UseAll(Side side, bool onlyConflicts)
        {
            if (ReadOnly) return;
            if (!onlyConflicts) { Document.TakeWhole(side, side == Side.Current ? WholeCurrent : WholeIncoming); return; }
            var choice = side == Side.Current ? Choice.Current : Choice.Incoming;
            Document.Apply(Document.Segments.Where(s => s.IsUnresolved).Select(s => new KeyValuePair<int, Choice>(s.Id, choice)).ToList());
        }

        // ---- Authors ----

        LineCommit[] currentAuthors, incomingAuthors, currentRemovals, incomingRemovals;
        /// <summary>Git is still finding out who wrote what.</summary>
        public bool AuthorsPending;

        public void SetAuthors(Side side, LineCommit[] lines, LineCommit[] removals)
        {
            if (side == Side.Current) { currentAuthors = lines; currentRemovals = removals; }
            else { incomingAuthors = lines; incomingRemovals = removals; }
            changeAuthors.Clear();
        }

        readonly Dictionary<(int, Side), List<LineCommit>> changeAuthors = new Dictionary<(int, Side), List<LineCommit>>();

        public bool HasAuthors => currentAuthors != null || incomingAuthors != null;

        LineCommit AuthorIn(Side side, int line)
        {
            var authors = side == Side.Current ? currentAuthors : incomingAuthors;
            return authors != null && line >= 0 && line < authors.Length ? authors[line] : null;
        }

        /// <summary>Commit behind a line of a panel. Result lines answer with the side they came from.</summary>
        public LineCommit AuthorOf(Role role, int line)
        {
            if (role == Role.Current) return AuthorIn(Side.Current, line);
            if (role == Role.Incoming) return AuthorIn(Side.Incoming, line);
            if (role == Role.Base || Document.Lines.Count == 0) return null;
            int index = Document.SegmentAt(line), offset = line - Document.ResultStart(index);
            var s = Document.Segments[index];
            if (s.Kind == SegmentKind.Manual) return null;
            if (s.Kind == SegmentKind.Stable) return AuthorIn(Side.Current, s.CurrentStart + offset) ?? AuthorIn(Side.Incoming, s.IncomingStart + offset);
            switch (s.Choice)
            {
                case Choice.Current: return AuthorIn(Side.Current, s.CurrentStart + offset);
                case Choice.Incoming: return AuthorIn(Side.Incoming, s.IncomingStart + offset);
                case Choice.CurrentIncoming: return offset < s.CurrentCount ? AuthorIn(Side.Current, s.CurrentStart + offset) : AuthorIn(Side.Incoming, s.IncomingStart + offset - s.CurrentCount);
                case Choice.IncomingCurrent: return offset < s.IncomingCount ? AuthorIn(Side.Incoming, s.IncomingStart + offset) : AuthorIn(Side.Current, s.CurrentStart + offset - s.IncomingCount);
                default: return null;
            }
        }

        /// <summary>
        /// Commits that made this side what it is in a change, most lines first. Lines the side
        /// left as they were don't count; for a removal, it is whoever removed them.
        /// </summary>
        public List<LineCommit> AuthorsOf(Segment s, Side side, out bool removed)
        {
            removed = s.Count(side) == 0;
            if (changeAuthors.TryGetValue((s.Id, side), out var known)) return known;
            var found = new List<LineCommit>();
            if (removed)
            {
                var removals = side == Side.Current ? currentRemovals : incomingRemovals;
                if (removals != null) for (int i = 0; i < s.BaseCount; i++) if (s.BaseStart + i < removals.Length) found.Add(removals[s.BaseStart + i]);
            }
            else
            {
                foreach (var hunk in LineDiff.Compute(Document.Input.BaseLines(s), Document.Input.SideLines(s, side)))
                    for (int i = hunk.BStart; i < hunk.BEnd; i++) found.Add(AuthorIn(side, s.Start(side) + i));
            }
            return changeAuthors[(s.Id, side)] = found.Where(c => c != null).GroupBy(c => c.Sha).OrderByDescending(g => g.Count()).Select(g => g.First()).ToList();
        }

        // ---- Texts and highlights ----

        public IReadOnlyList<string> LinesOf(Role role)
        {
            switch (role)
            {
                case Role.Current: return Document.Input.Current;
                case Role.Incoming: return Document.Input.Incoming;
                case Role.Base: return Document.Input.Base;
                default: return Document.Lines;
            }
        }

        /// <summary>What changed inside the lines of a segment: a side against the base, or the base against a side.</summary>
        public Span[][] Highlights(Segment s, Role role, Side against)
        {
            var key = (s.Id * 2 + (role == Role.Base ? (int)against : 0), role);
            if (highlights.TryGetValue(key, out var spans)) return spans;
            var input = Document.Input;
            spans = role == Role.Base
                ? WordDiff.Highlight(input.SideLines(s, against), input.BaseLines(s), Settings.IgnoreWhitespace)
                : WordDiff.Highlight(input.BaseLines(s), input.SideLines(s, role == Role.Current ? Side.Current : Side.Incoming), Settings.IgnoreWhitespace);
            return highlights[key] = spans;
        }

        public void ClearHighlights() => highlights.Clear();

        /// <summary>One short sentence saying why the merge needs a person here.</summary>
        public string Reason(Segment s)
        {
            if (s.Suggestion == SuggestionKind.OnlyWhitespace) return Strings.T("why.ws");
            if (s.Suggestion == SuggestionKind.CurrentOnlyWhitespace) return Strings.T("why.oneside.ws", CurrentName);
            if (s.Suggestion == SuggestionKind.IncomingOnlyWhitespace) return Strings.T("why.oneside.ws", IncomingName);
            if (s.CurrentCount == 0) return Strings.T("why.removed", CurrentName, IncomingName);
            if (s.IncomingCount == 0) return Strings.T("why.removed", IncomingName, CurrentName);
            return Strings.T(s.BaseCount == 0 ? "why.added" : "why.both");
        }

        public string ChoiceText(Segment s)
        {
            if (s.Kind == SegmentKind.Manual) return Strings.T("kind.manual");
            if (s.Change == ChangeKind.Same && s.Choice == Choice.Current) return Strings.T("kind.same");
            switch (s.Choice)
            {
                case Choice.Current: return Strings.T("kind.from", CurrentName);
                case Choice.Incoming: return Strings.T("kind.from", IncomingName);
                case Choice.CurrentIncoming:
                case Choice.IncomingCurrent: return Strings.T("choice.Both");
                default: return Strings.T("choice." + s.Choice);
            }
        }
    }
}
