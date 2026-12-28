using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Conflictz.Engine;
using Conflictz.IO;

namespace Conflictz.UI
{
    /// <summary>
    /// One panel of code. Paints only the visible rows, shows what each change
    /// contributes and, for the result, is also the text editor.
    /// </summary>
    public sealed class CodePane : FrameworkElement
    {
        const double CheckSize = 14, StripeWidth = 4, TextPad = 8, BarHeight = 9;

        readonly Workspace w;
        readonly Role role;
        readonly LineStates states;
        readonly LineStates baseStates;
        readonly DrawingVisual caretVisual = new DrawingVisual();
        readonly DispatcherTimer blink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        readonly DispatcherTimer autoScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        readonly Dictionary<int, ConflictCard> cards = new Dictionary<int, ConflictCard>();
        TextPos caret, anchor;
        double desiredX = -1;
        bool caretOn, selecting, wordSelecting, scrollingBar;
        double barGrab;
        int hoverSegment = -1, hoverCheck = -1, hoverPill = -1, hoverAuthor = -1;
        Point lastMouse;
        double shownAuthorWidth;
        readonly DispatcherTimer tipDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        System.Windows.Controls.ToolTip tip;
        string tipText;

        public Role Role => role;
        public event Action CaretMoved;
        public event Action HashCopied;
        public TextPos Caret => caret;
        public bool Editable => role == Role.Result && !w.ReadOnly;
        PaneGroup Group => w.GroupOf(role);
        LinePainter Painter => w.Painter;
        IReadOnlyList<string> Lines => w.LinesOf(role);
        bool IsSide => role == Role.Current || role == Role.Incoming;
        Side OwnSide => role == Role.Current ? Side.Current : Side.Incoming;

        public CodePane(Workspace workspace, Role role)
        {
            w = workspace;
            this.role = role;
            var language = Highlighter.For(w.FileName);
            states = new LineStates(language, Lines);
            baseStates = role == Role.Base ? states : new LineStates(language, w.Document.Input.Base);
            Focusable = true;
            FocusVisualStyle = null;
            ClipToBounds = true;
            SnapsToDevicePixels = true;
            AddVisualChild(caretVisual);
            blink.Tick += (s, e) => { caretOn = !caretOn; PaintCaret(); };
            autoScroll.Tick += (s, e) => DragSelection(lastMouse);
            tipDelay.Tick += (s, e) => OpenTip();
            System.Windows.Automation.AutomationProperties.SetAutomationId(this, "pane-" + role.ToString().ToLowerInvariant());
            System.Windows.Automation.AutomationProperties.SetName(this, Strings.T("role." + role.ToString().ToLowerInvariant()));

            Loaded += (s, e) =>
            {
                w.Updated += Refresh; w.ScrolledX += Refresh; w.Main.Scrolled += Refresh; if (w.Docked != null) w.Docked.Scrolled += Refresh;
                if (role == Role.Result) w.Document.Changed += OnDocumentChanged;
                Refresh();
            };
            Unloaded += (s, e) =>
            {
                w.Updated -= Refresh; w.ScrolledX -= Refresh; w.Main.Scrolled -= Refresh; if (w.Docked != null) w.Docked.Scrolled -= Refresh;
                w.Document.Changed -= OnDocumentChanged;
                blink.Stop(); autoScroll.Stop(); Tip(null);
            };
        }

        void Refresh()
        {
            InvalidateVisual();
            // The author column changes how much text fits, which the arrange pass reports.
            if (role == Role.Result || shownAuthorWidth != AuthorWidth) InvalidateArrange();
            shownAuthorWidth = AuthorWidth;
        }

        void OnDocumentChanged()
        {
            states.InvalidateFrom(w.Document.FirstChangedLine);
            caret = anchor = Clamp(w.Document.Caret);
            desiredX = -1;
            CaretMoved?.Invoke();
        }

        TextPos Clamp(TextPos pos)
        {
            if (Lines.Count == 0) return default;
            int line = Math.Max(0, Math.Min(Lines.Count - 1, pos.Line));
            return new TextPos(line, Math.Max(0, Math.Min(Lines[line].Length, line == pos.Line ? pos.Column : 0)));
        }

        // ---- Geometry ----

        /// <summary>Column with the author of each line, at the far left of the side panels when asked for.</summary>
        double AuthorWidth => IsSide && w.Settings.ShowAuthors ? Math.Round(Math.Min(Theme.Current.UiSize * 13, ActualWidth * 0.35)) : 0;
        /// <summary>Where the line numbers end.</summary>
        double NumberWidth => AuthorWidth + Math.Max(3, Lines.Count.ToString().Length) * Painter.CharWidth + 10;
        double GutterWidth => NumberWidth + (IsSide ? CheckSize + 6 : 0) + StripeWidth;
        double TextLeft => GutterWidth + TextPad;
        double TextRoom => Math.Max(1, ActualWidth - TextLeft);
        bool HasBar => w.MaxScrollX + 40 > TextRoom;
        double RowY(int row) => Math.Round((row * Painter.RowHeight - Group.ScrollY) * Ui.Scale(this)) / Ui.Scale(this);
        int RowAtY(double y) => Math.Max(0, Math.Min(Group.Map.Rows - 1, (int)Math.Floor((y + Group.ScrollY) / Painter.RowHeight)));

        protected override Size MeasureOverride(Size available)
        {
            UpdateCards(new Size(double.IsInfinity(available.Width) ? 400 : available.Width, ActualHeight), measureOnly: true);
            return new Size(double.IsInfinity(available.Width) ? 400 : available.Width, double.IsInfinity(available.Height) ? 300 : available.Height);
        }

        protected override Size ArrangeOverride(Size size)
        {
            if (Painter != null)
            {
                if (role == Role.Result)
                {
                    bool compact = size.Width - GutterWidth < 620;
                    if (compact != w.CompactCards) Dispatcher.BeginInvoke((Action)(() => w.SetCompactCards(compact)));
                }
                if (IsSide) w.TextRoom = Math.Max(40, size.Width - (TextLeft - AuthorWidth) - (w.Settings.ShowAuthors ? Math.Round(Math.Min(Theme.Current.UiSize * 13, size.Width * 0.35)) : 0));
                if (Math.Abs(Group.Viewport - size.Height) > 0.5) { Group.Viewport = size.Height; Group.ScrollTo(Group.ScrollY); }
                UpdateCards(size, measureOnly: false);
                PaintCaret();
            }
            return size;
        }

        protected override int VisualChildrenCount => 1 + cards.Count;
        protected override Visual GetVisualChild(int index) => index < cards.Count ? (Visual)cards.Values.ElementAt(index) : caretVisual;
        protected override System.Collections.IEnumerator LogicalChildren => cards.Values.GetEnumerator();

        /// <summary>
        /// Keeps a live card for each open conflict on screen and drops the others. Takes the size
        /// from the layout in progress: ActualWidth still has the previous one at that point.
        /// </summary>
        void UpdateCards(Size size, bool measureOnly)
        {
            if (role != Role.Result || Painter == null || Group.Map == null) return;
            if (measureOnly) { foreach (var card in cards.Values) card.Measure(new Size(Math.Max(80, size.Width - GutterWidth - 12), card.DesiredHeight)); return; }

            var needed = new HashSet<int>();
            if (!w.ReadOnly)
                for (int row = RowAtY(0), end = RowAtY(size.Height); row <= end;)
                {
                    int index = Group.Map.SegmentAt(row);
                    var s = w.Document.Segments[index];
                    if (s.IsUnresolved) needed.Add(s.Id);
                    row = Math.Max(row + 1, Group.Map.FirstRow(index) + Group.Map.RowCount(index));
                }
            bool changed = !needed.SetEquals(cards.Keys);
            foreach (int id in cards.Keys.Where(id => !needed.Contains(id)).ToList())
            {
                bool focused = cards[id].IsKeyboardFocusWithin;
                RemoveVisualChild(cards[id]);
                RemoveLogicalChild(cards[id]);
                cards.Remove(id);
                if (focused) Focus();
            }
            foreach (int id in needed)
            {
                int index = w.Document.IndexOf(id);
                if (!cards.TryGetValue(id, out var card))
                {
                    card = new ConflictCard(w, id);
                    cards[id] = card;
                    AddLogicalChild(card);
                    AddVisualChild(card);
                }
                card.Update();
                double width = Math.Max(80, size.Width - GutterWidth - 12), height = w.CardHeight(w.Document.Segments[index]);
                card.DesiredHeight = height;
                card.Measure(new Size(width, height));
                card.Arrange(new Rect(GutterWidth + 6, RowY(Group.Map.FirstRow(index)) + 3, width, height));
            }
            // Screen readers keep the list of children they saw first unless told it changed.
            if (changed && UIElementAutomationPeer.FromElement(this) is AutomationPeer peer)
            {
                peer.ResetChildrenCache();
                peer.InvalidatePeer();
            }
        }

        // ---- Painting ----

        Color SideColor(Side side) => side == Side.Current ? Theme.Current.Ours : Theme.Current.Theirs;

        Color ToneOf(Segment s)
        {
            var theme = Theme.Current;
            if (s.Kind == SegmentKind.Manual) return theme.Manual;
            if (IsSide) return s.Change == ChangeKind.Same ? theme.Ok : SideColor(OwnSide);
            if (role == Role.Base) return theme.Removed;
            switch (s.Choice)
            {
                case Choice.Current: return s.Change == ChangeKind.Same ? theme.Ok : theme.Ours;
                case Choice.Incoming: return theme.Theirs;
                case Choice.Unresolved: return theme.Danger;
                case Choice.Base: return theme.Dim;
                default: return theme.Manual;
            }
        }

        bool Marks(Segment s) => s.Kind == SegmentKind.Manual ? role == Role.Result : s.Kind == SegmentKind.Change && (!IsSide || s.Touches(OwnSide)) && (role != Role.Base || s.BaseCount > 0);

        protected override void OnRender(DrawingContext dc)
        {
            var theme = Theme.Current;
            dc.DrawRectangle(theme.Brush(theme.Editor), null, new Rect(RenderSize));
            if (Painter == null || Group.Map == null || Group.Map.Rows == 0) return;

            double height = Painter.RowHeight, textLeft = TextLeft - w.ScrollX;
            int from = RowAtY(0), to = RowAtY(ActualHeight);
            var rows = new Row[to - from + 1];
            for (int i = 0; i < rows.Length; i++) rows[i] = Group.Map.At(role, from + i);
            var segments = w.Document.Segments;
            var textArea = new RectangleGeometry(new Rect(GutterWidth, 0, Math.Max(0, ActualWidth - GutterWidth), ActualHeight));
            textArea.Freeze();

            // Backgrounds, one rectangle per run of equal rows.
            for (int i = 0; i < rows.Length; i++)
            {
                double y = RowY(from + i), bottom = RowY(from + i + 1);
                PaintRowBackground(dc, rows[i], segments[rows[i].Segment], new Rect(0, y, ActualWidth, bottom - y));
            }

            dc.PushClip(textArea);
            PaintMarksInsideLines(dc, rows, from, textLeft, height);
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                double y = RowY(from + i);
                if (row.Kind == RowKind.Line)
                {
                    bool discarded = IsDiscarded(segments[row.Segment]);
                    if (discarded) dc.PushOpacity(0.5);
                    Painter.Draw(dc, Lines[row.Line], states.At(row.Line), new Point(textLeft, y));
                    if (discarded) dc.Pop();
                }
                else if (row.Kind == RowKind.Removed)
                {
                    dc.PushOpacity(0.75);
                    Painter.Draw(dc, w.Document.Input.Base[row.Line], baseStates.At(row.Line), new Point(textLeft, y));
                    dc.Pop();
                }
                else if (row.Kind == RowKind.Fold) PaintNote(dc, Strings.T("fold", Group.Map.Hidden(row.Segment)), y, height, theme.Dim);
            }
            dc.Pop();

            PaintGutter(dc, rows, from);
            if (AuthorWidth > 0) PaintAuthors(dc, rows, from);
            PaintSegments(dc, from, to);
            PaintBar(dc);
        }

        /// <summary>A version that was considered and left out of the result.</summary>
        bool IsDiscarded(Segment s) => IsSide && s.IsConflict && !s.IsUnresolved && s.Choice != Choice.Edited && !s.Takes(OwnSide);

        void PaintRowBackground(DrawingContext dc, Row row, Segment s, Rect area)
        {
            var theme = Theme.Current;
            if (row.Kind == RowKind.Filler)
            {
                bool changed = s.Kind == SegmentKind.Change;
                dc.DrawRectangle(theme.Brush(theme.Gap(changed)), null, area);
                return;
            }
            if (row.Kind == RowKind.Fold) { dc.DrawRectangle(theme.Brush(Theme.Mix(theme.Border, theme.Editor, 0.4)), null, area); return; }
            if (row.Kind == RowKind.Removed) { dc.DrawRectangle(theme.Brush(theme.Tint(theme.Removed, 0.11)), null, area); return; }
            if (row.Kind == RowKind.Card) { dc.DrawRectangle(theme.Brush(theme.Tint(theme.Danger, 0.06)), null, area); return; }
            if (!Marks(s)) return;
            dc.DrawRectangle(theme.Brush(IsDiscarded(s) ? theme.Tint(theme.Dim, 0.07) : theme.Tint(ToneOf(s), role == Role.Result ? 0.08 : 0.11)), null, area);
        }

        void PaintMarksInsideLines(DrawingContext dc, Row[] rows, int from, double textLeft, double height)
        {
            var theme = Theme.Current;
            var segments = w.Document.Segments;
            var start = caret < anchor ? caret : anchor;
            var end = caret < anchor ? anchor : caret;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                if (row.Kind != RowKind.Line && row.Kind != RowKind.Removed) continue;
                var s = segments[row.Segment];
                double y = RowY(from + i);
                string line = row.Kind == RowKind.Removed ? w.Document.Input.Base[row.Line] : Lines[row.Line];

                if (s.Kind == SegmentKind.Change && role != Role.Result && Marks(s) && !IsDiscarded(s))
                {
                    bool removed = row.Kind == RowKind.Removed || role == Role.Base;
                    var against = IsSide ? OwnSide : s.Touches(Side.Current) ? Side.Current : Side.Incoming;
                    var spans = w.Highlights(s, removed ? Role.Base : role, against);
                    int index = row.Line - (removed ? s.BaseStart : s.Start(OwnSide));
                    if (index >= 0 && index < spans.Length && spans[index] != null)
                    {
                        var brush = theme.Brush(theme.Tint(removed ? theme.Removed : ToneOf(s), 0.3));
                        foreach (var span in spans[index]) Mark(dc, brush, line, span.Start, span.End, textLeft, y, height);
                    }
                }
                if (row.Kind == RowKind.Line && w.Search.Length > 0)
                    for (int at = line.IndexOf(w.Search, StringComparison.CurrentCultureIgnoreCase); at >= 0; at = line.IndexOf(w.Search, at + w.Search.Length, StringComparison.CurrentCultureIgnoreCase))
                    {
                        Mark(dc, theme.Brush(theme.Tint(theme.Warn, 0.35)), line, at, Math.Min(line.Length, at + w.Search.Length), textLeft, y, height);
                        if (at + w.Search.Length >= line.Length) break;
                    }
                if (row.Kind == RowKind.Line && start != end && row.Line >= start.Line && row.Line <= end.Line)
                {
                    int a = row.Line == start.Line ? start.Column : 0, b = row.Line == end.Line ? end.Column : line.Length;
                    double extra = row.Line < end.Line ? Painter.CharWidth * 0.6 : 0;
                    double left = textLeft + Painter.X(line, a), right = textLeft + Painter.X(line, b) + extra;
                    if (right > left) dc.DrawRectangle(theme.Brush(theme.Tint(theme.Accent, IsKeyboardFocused ? 0.32 : 0.18)), null, new Rect(left, y, right - left, height));
                }
            }
        }

        void Mark(DrawingContext dc, Brush brush, string line, int a, int b, double textLeft, double y, double height)
        {
            double left = textLeft + Painter.X(line, a), right = textLeft + Painter.X(line, b);
            if (right > 0 && left < ActualWidth) dc.DrawRectangle(brush, null, new Rect(left, y + 1, Math.Max(2, right - left), height - 2));
        }

        void PaintNote(DrawingContext dc, string text, double y, double height, Color color)
        {
            var label = Ui.Text(this, text, Theme.Current.UiSize - 1, color);
            dc.DrawText(label, new Point(TextLeft, y + (height - label.Height) / 2));
        }

        void PaintGutter(DrawingContext dc, Row[] rows, int from)
        {
            var theme = Theme.Current;
            var segments = w.Document.Segments;
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                double y = RowY(from + i), bottom = RowY(from + i + 1);
                if (row.Kind == RowKind.Line) Painter.DrawNumber(dc, row.Line + 1, NumberWidth - 4, y);
                var s = segments[row.Segment];
                if (row.Kind == RowKind.Fold || !Marks(s)) continue;
                var tone = IsDiscarded(s) ? Theme.Mix(theme.Dim, theme.Editor, 0.5) : ToneOf(s);
                double x = GutterWidth - StripeWidth;
                if (role == Role.Result && (s.Choice == Choice.CurrentIncoming || s.Choice == Choice.IncomingCurrent || s.Choice == Choice.Combined))
                {
                    // Both sides are in here, so both colors are.
                    dc.DrawRectangle(theme.Brush(theme.Ours), null, new Rect(x, y, StripeWidth / 2, bottom - y));
                    dc.DrawRectangle(theme.Brush(theme.Theirs), null, new Rect(x + StripeWidth / 2, y, StripeWidth / 2, bottom - y));
                }
                else dc.DrawRectangle(theme.Brush(tone), null, new Rect(x, y, StripeWidth, bottom - y));
            }
        }

        /// <summary>Name and date on the first line of each run by the same commit, so the column reads at a glance.</summary>
        void PaintAuthors(DrawingContext dc, Row[] rows, int from)
        {
            var theme = Theme.Current;
            LineCommit above = null;
            for (int i = 0; i < rows.Length; i++)
            {
                if (rows[i].Kind != RowKind.Line) { if (rows[i].Kind != RowKind.Removed) above = null; continue; }
                var commit = w.AuthorOf(role, rows[i].Line);
                bool same = commit != null && above != null && commit.Sha == above.Sha;
                above = commit;
                if (commit == null || same) continue;
                double y = RowY(from + i), size = theme.UiSize - 2;
                var color = Marks(w.Document.Segments[rows[i].Segment]) ? SideColor(OwnSide) : theme.Dim;
                var date = Ui.Text(this, commit.When.ToString("dd/MM/yy"), size, theme.Dim);
                double dateLeft = AuthorWidth - date.Width - 4;
                dc.DrawText(date, new Point(dateLeft, y + (Painter.RowHeight - date.Height) / 2));
                Fitted(dc, commit.Author, size, color, 6, y, dateLeft - 12);
            }
            dc.DrawRectangle(theme.Brush(theme.Border), null, new Rect(AuthorWidth, 0, 1, ActualHeight));
        }

        /// <summary>Text cut with an ellipsis, vertically centered in a row.</summary>
        void Fitted(DrawingContext dc, string text, double size, Color color, double x, double y, double width)
        {
            if (width < 12) return;
            var label = Ui.Text(this, text, size, color);
            label.MaxTextWidth = width;
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(label, new Point(x, y + (Painter.RowHeight - label.Height) / 2));
        }

        /// <summary>
        /// Free space of a conflict where its authors are named: under the "use" button when
        /// there is a row for it, beside the button otherwise. Empty when there is none.
        /// </summary>
        internal Rect AuthorArea(Segment s, int index)
        {
            if (!s.IsConflict) return Rect.Empty;
            int first = Group.Map.FirstRow(index), count = Group.Map.RowCount(index), own = Math.Max(1, Group.Map.OwnRows(role, index));
            if (own >= count) return Rect.Empty;
            double height = Painter.RowHeight, below = RowY(first + own), right = ActualWidth - 8;
            if (!HasPill(s)) return new Rect(TextLeft, below, Math.Max(0, right - TextLeft), height);
            // Two rows when there are: who and when, then what for. With just two spare rows it takes the last one, never the next change.
            if (own + 1 < count) return new Rect(TextLeft, Math.Min(below + height + 7, RowY(first + count) - height), Math.Max(0, right - TextLeft), own + 3 < count ? height * 2 : height);
            var pill = PillArea(s, index, out _);
            double x = pill.Right + 10;
            return pill.Y < below || right - x < 100 ? Rect.Empty : new Rect(x, pill.Y + (pill.Height - height) / 2, right - x, height);
        }

        string AuthorSummary(Segment s) => Authors.Summary(w.AuthorsOf(s, OwnSide, out bool removed), removed) ?? (w.AuthorsPending ? Strings.T("author.pending") : null);

        void PaintAuthorSummary(DrawingContext dc, Segment s, int index)
        {
            var area = AuthorArea(s, index);
            string text = area.IsEmpty ? null : AuthorSummary(s);
            if (text == null) return;
            double size = Theme.Current.UiSize - 1;
            var color = hoverAuthor == s.Id ? Theme.Current.Text : Theme.Current.Dim;
            int split = text.IndexOf(Authors.Separator, StringComparison.Ordinal);
            if (area.Height > Painter.RowHeight && split > 0 && Ui.Text(this, text, size, color).Width > area.Width)
            {
                Fitted(dc, text.Substring(split + Authors.Separator.Length), size, color, area.X, area.Y + Painter.RowHeight, area.Width);
                text = text.Substring(0, split);
            }
            Fitted(dc, text, size, color, area.X, area.Y, area.Width);
        }

        Rect CheckBox(double y) => new Rect(NumberWidth, Math.Round(y + (Painter.RowHeight - CheckSize) / 2), CheckSize, CheckSize);

        /// <summary>What sits on top of each change: outline of the active one, checkbox, notes and the "use" button.</summary>
        void PaintSegments(DrawingContext dc, int from, int to)
        {
            var theme = Theme.Current;
            for (int row = from; row <= to;)
            {
                int index = Group.Map.SegmentAt(row);
                var s = w.Document.Segments[index];
                int first = Group.Map.FirstRow(index), count = Group.Map.RowCount(index);
                row = Math.Max(row + 1, first + count);
                if (s.Kind != SegmentKind.Change) continue;
                double top = RowY(first), bottom = RowY(first + count);

                if (role != Role.Result && count > 0 && Group.Map.At(role, first).Kind == RowKind.Filler && s.BaseCount > 0 && Marks(s))
                    PaintNote(dc, s.Change == ChangeKind.Same ? Strings.T("gone.both") : Strings.T("gone", role == Role.Base ? "" : w.Name(OwnSide)), top, Painter.RowHeight, theme.Dim);

                if (s.Id == w.ActiveId)
                {
                    var pen = Ui.Pen(s.IsUnresolved ? theme.Danger : theme.Accent, 1.5);
                    dc.DrawLine(pen, new Point(0, top + 0.75), new Point(ActualWidth, top + 0.75));
                    dc.DrawLine(pen, new Point(0, Math.Max(top + 2, bottom - 0.75)), new Point(ActualWidth, Math.Max(top + 2, bottom - 0.75)));
                }
                if (!IsSide || !s.Touches(OwnSide)) continue;
                double y = StickyTop(top, bottom);
                Ui.DrawCheck(dc, CheckBox(y), s.Takes(OwnSide), ToneOf(s), hoverCheck == s.Id && !w.ReadOnly);
                if (HasPill(s)) PaintPill(dc, s, index);
                PaintAuthorSummary(dc, s, index);
            }
        }

        /// <summary>Controls of a change taller than the view stay reachable at its top edge.</summary>
        double StickyTop(double top, double bottom) => Math.Max(top, Math.Min(0, bottom - Painter.RowHeight));

        /// <summary>Settled conflicts show it only under the mouse: the checkbox already tells the state and the code stays readable.</summary>
        bool HasPill(Segment s) => IsSide && !w.ReadOnly && s.IsConflict && (s.IsUnresolved || s.Id == hoverSegment);

        string PillText(Segment s)
        {
            if (s.Takes(OwnSide)) return Strings.T("use.taken");
            bool other = s.Choice == Choice.Current || s.Choice == Choice.Incoming;
            return Strings.T(other ? "use.add" : "use", Shorten(w.Name(OwnSide), 26));
        }

        public static string Shorten(string name, int length) => name.Length <= length ? name : name.Substring(0, length / 2) + "…" + name.Substring(name.Length - (length - length / 2 - 1));

        /// <summary>
        /// Right below the side's own lines, so it never covers the code being judged.
        /// Only when they fill the whole block does it go over the end of the first one.
        /// </summary>
        internal Rect PillArea(Segment s, int index, out FormattedText label)
        {
            label = Ui.Text(this, PillText(s), Theme.Current.UiSize - 1, Colors.Black, true);
            double height = Painter.RowHeight, width = Math.Max(20, Math.Min(ActualWidth - GutterWidth - 12, Math.Ceiling(label.WidthIncludingTrailingWhitespace) + 20));
            int first = Group.Map.FirstRow(index), count = Group.Map.RowCount(index), own = Math.Max(1, Group.Map.OwnRows(role, index));
            double top = RowY(first), bottom = RowY(first + count), below = RowY(first + own);
            bool free = own < count && below >= 0 && below + height <= ActualHeight;
            // With exactly two spare rows the second one belongs to the author.
            double end = own + 2 == count ? below + height : bottom - 2;
            return free ? new Rect(TextLeft, below + 2, width, Math.Min(height + 4, end - below - 2)) : new Rect(ActualWidth - width - 8, StickyTop(top, bottom) + 1, width, height - 2);
        }

        void PaintPill(DrawingContext dc, Segment s, int index)
        {
            var theme = Theme.Current;
            var area = PillArea(s, index, out var label);
            var tone = ToneOf(s);
            bool taken = s.Takes(OwnSide), hot = hoverPill == s.Id;
            var fill = taken ? Theme.Mix(tone, theme.Editor, hot ? 0.4 : 0.22) : hot ? Theme.Mix(theme.Dark ? Colors.White : Colors.Black, tone, 0.15) : tone;
            dc.DrawRoundedRectangle(theme.Brush(fill), Ui.Pen(tone), new Rect(area.X + 0.5, area.Y + 0.5, area.Width - 1, area.Height - 1), 4, 4);
            label.SetForegroundBrush(theme.Brush(taken ? theme.Text : Theme.On(fill)));
            label.MaxTextWidth = Math.Max(1, area.Width - 10);
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(label, new Point(area.X + Math.Max(5, (area.Width - label.WidthIncludingTrailingWhitespace) / 2), area.Y + (area.Height - label.Height) / 2));
        }

        Rect BarThumb
        {
            get
            {
                double total = w.MaxScrollX + 40, track = ActualWidth - GutterWidth - 4;
                double width = Math.Max(24, track * TextRoom / total);
                return new Rect(GutterWidth + 2 + (track - width) * w.ScrollX / Math.Max(1, total - TextRoom), ActualHeight - BarHeight, width, BarHeight - 2);
            }
        }

        void PaintBar(DrawingContext dc)
        {
            if (!HasBar) return;
            var theme = Theme.Current;
            dc.DrawRoundedRectangle(theme.Brush(Theme.Mix(theme.Dim, theme.Editor, scrollingBar ? 0.7 : 0.38)), null, BarThumb, 3, 3);
        }

        void PaintCaret()
        {
            using (var dc = caretVisual.RenderOpen())
            {
                if (!caretOn || !IsKeyboardFocused || !Editable || Lines.Count == 0 || Painter == null) return;
                double y = RowY(Group.Map.RowOf(role, caret.Line)), x = TextLeft - w.ScrollX + Painter.X(Lines[caret.Line], caret.Column);
                if (x < GutterWidth || Group.Map.FoldHiding(role, caret.Line) >= 0) return;
                dc.DrawRectangle(Theme.Current.Brush(Theme.Current.Text), null, new Rect(Math.Round(x), y + 1, 1.6, Painter.RowHeight - 2));
            }
        }

        // ---- Focus ----

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            if (e.NewFocus != this) return;
            ShowCaret();
            InvalidateVisual();
            CaretMoved?.Invoke();
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            blink.Stop();
            caretOn = false;
            w.Document.BreakTyping();
            PaintCaret();
            InvalidateVisual();
        }

        void ShowCaret()
        {
            caretOn = true;
            blink.Stop();
            if (Editable && IsKeyboardFocused) blink.Start();
            PaintCaret();
        }

        // ---- Mouse ----

        enum Hit { Text, Gutter, Pill, Author, Fold, Bar }

        Hit HitTest(Point p, out Segment s, out Row row)
        {
            int at = RowAtY(p.Y);
            row = Group.Map.At(role, at);
            s = w.Document.Segments[row.Segment];
            if (HasBar && p.Y >= ActualHeight - BarHeight && p.X >= GutterWidth) return Hit.Bar;
            if (row.Kind == RowKind.Fold) return Hit.Fold;
            if (IsSide && s.Touches(OwnSide) && p.Y + Group.ScrollY < Group.Map.Rows * Painter.RowHeight)
            {
                if (HasPill(s) && PillArea(s, row.Segment, out _).Contains(p)) return Hit.Pill;
                if (AuthorArea(s, row.Segment).Contains(p) && w.AuthorsOf(s, OwnSide, out _).Count > 0) return Hit.Author;
                if (p.X >= NumberWidth - 4 && p.X < GutterWidth + 2) return Hit.Gutter;
            }
            return Hit.Text;
        }

        TextPos PositionAt(Point p)
        {
            if (Lines.Count == 0) return default;
            int row = RowAtY(p.Y);
            var info = Group.Map.At(role, row);
            // Rows without text of their own answer with the nearest line above, or the first one.
            for (int r = row; info.Kind != RowKind.Line && r > 0;) info = Group.Map.At(role, --r);
            if (info.Kind != RowKind.Line) return default;
            string line = Lines[info.Line];
            return new TextPos(info.Line, Painter.IndexAt(line, p.X - TextLeft + w.ScrollX));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (e.OriginalSource != this) return;
            Focus();
            Press(e.GetPosition(this), e.ClickCount, Keyboard.Modifiers);
            if (selecting || scrollingBar) CaptureMouse();
            e.Handled = true;
        }

        /// <summary>Left click, separated from the event so tests can drive it.</summary>
        public void Press(Point p, int clicks, ModifierKeys modifiers)
        {
            Tip(null);
            var hit = HitTest(p, out var s, out var row);
            switch (hit)
            {
                case Hit.Bar:
                    scrollingBar = true;
                    barGrab = BarThumb.Contains(p) ? p.X - BarThumb.X : BarThumb.Width / 2;
                    DragBar(p);
                    return;
                case Hit.Fold: w.Unfold(s); return;
                case Hit.Pill:
                case Hit.Gutter: w.Toggle(s.Id, OwnSide); return;
                case Hit.Author: CopyHash(w.AuthorsOf(s, OwnSide, out _)[0]); return;
            }
            if (s.Kind == SegmentKind.Change && s.Id != w.ActiveId) w.Activate(s.Id, false);
            else if (s.Kind != SegmentKind.Change && w.ActiveId >= 0 && role != Role.Result) w.Activate(-1, false);
            if (Lines.Count == 0) return;
            w.Document.BreakTyping();
            var pos = PositionAt(p);
            string line = Lines[pos.Line];
            wordSelecting = clicks == 2;
            if (clicks >= 3) { anchor = new TextPos(pos.Line, 0); caret = pos.Line + 1 < Lines.Count ? new TextPos(pos.Line + 1, 0) : new TextPos(pos.Line, line.Length); }
            else if (clicks == 2) { anchor = new TextPos(pos.Line, WordEdge(line, pos.Column, -1)); caret = new TextPos(pos.Line, WordEdge(line, pos.Column, 1)); }
            else { caret = pos; if ((modifiers & ModifierKeys.Shift) == 0) anchor = pos; }
            selecting = clicks < 3;
            desiredX = -1;
            AfterCaret(false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var p = lastMouse = e.GetPosition(this);
            if (scrollingBar) { DragBar(p); return; }
            if (selecting && e.LeftButton == MouseButtonState.Pressed)
            {
                bool outside = p.Y < 0 || p.Y > ActualHeight || p.X > ActualWidth || p.X < GutterWidth;
                if (outside != autoScroll.IsEnabled) autoScroll.IsEnabled = outside;
                DragSelection(p);
                return;
            }
            if (e.OriginalSource == this) Hover(p); else Hover(null);
        }

        void Hover(Point? p)
        {
            int segment = -1, check = -1, pill = -1, author = -1;
            string details = null;
            Cursor cursor = null;
            if (p.HasValue && Painter != null && Group.Map.Rows > 0)
            {
                var hit = HitTest(p.Value, out var s, out var row);
                segment = s.Id;
                if (hit == Hit.Author)
                {
                    author = s.Id;
                    details = string.Join("\n\n", w.AuthorsOf(s, OwnSide, out _).Take(4).Select(Authors.Details)) + "\n\n" + Strings.T("author.copy");
                }
                else if (p.Value.X < NumberWidth - 4 && row.Kind == RowKind.Line && w.AuthorOf(role, row.Line) is LineCommit commit) details = Authors.Details(commit);
                if (hit == Hit.Gutter || hit == Hit.Pill) check = s.Id;
                if (hit == Hit.Pill) pill = s.Id;
                cursor = hit == Hit.Text ? (p.Value.X >= GutterWidth ? Cursors.IBeam : Cursors.Arrow) : hit == Hit.Bar ? Cursors.Arrow : Cursors.Hand;
                if (w.ReadOnly && (hit == Hit.Gutter || hit == Hit.Pill)) cursor = Cursors.Arrow;
            }
            Cursor = cursor;
            Tip(details);
            if (segment == hoverSegment && check == hoverCheck && pill == hoverPill && author == hoverAuthor) return;
            hoverAuthor = author;
            hoverSegment = segment;
            hoverCheck = check;
            hoverPill = pill;
            InvalidateVisual();
        }

        void CopyHash(LineCommit commit)
        {
            SetClipboard(commit.Sha);
            HashCopied?.Invoke();
        }

        /// <summary>
        /// Shows details next to the mouse after a pause. WPF's own tooltips belong to an
        /// element, and here a whole panel of lines is a single one.
        /// </summary>
        void Tip(string text)
        {
            if (text == tipText) return;
            tipText = text;
            tipDelay.Stop();
            if (tip != null) { tip.IsOpen = false; tip = null; }
            if (text != null) tipDelay.Start();
        }

        void OpenTip()
        {
            tipDelay.Stop();
            if (tipText == null || !IsMouseOver) return;
            tip = Ui.Tooltip(tipText);
            tip.PlacementTarget = this;
            tip.Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse;
            tip.IsOpen = true;
        }

        void DragSelection(Point p)
        {
            double step = Painter.RowHeight;
            if (p.Y < 0) Group.ScrollTo(Group.ScrollY - step * (1 + -p.Y / 40));
            else if (p.Y > ActualHeight) Group.ScrollTo(Group.ScrollY + step * (1 + (p.Y - ActualHeight) / 40));
            if (p.X > ActualWidth) w.ScrollXTo(w.ScrollX + Painter.CharWidth * 4, TextRoom);
            else if (p.X < GutterWidth) w.ScrollXTo(w.ScrollX - Painter.CharWidth * 4, TextRoom);
            var pos = PositionAt(new Point(p.X, Math.Max(0, Math.Min(ActualHeight - 1, p.Y))));
            if (wordSelecting && Lines.Count > 0) pos = new TextPos(pos.Line, WordEdge(Lines[pos.Line], pos.Column, pos < anchor ? -1 : 1));
            if (pos == caret) return;
            caret = pos;
            AfterCaret(false);
        }

        void DragBar(Point p)
        {
            double track = ActualWidth - GutterWidth - 4 - BarThumb.Width;
            w.ScrollXTo((p.X - barGrab - GutterWidth - 2) / Math.Max(1, track) * (w.MaxScrollX + 40 - TextRoom), TextRoom);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            Release();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); Release(); }

        public void Release()
        {
            autoScroll.Stop();
            bool redraw = scrollingBar;
            selecting = scrollingBar = false;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (redraw) InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); if (!selecting) Hover(null); }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            Wheel(e.Delta, Keyboard.Modifiers);
            e.Handled = true;
        }

        public void Wheel(int delta, ModifierKeys modifiers)
        {
            Tip(null);
            if ((modifiers & ModifierKeys.Control) != 0) w.Settings.EditorFontSize = w.Settings.EditorFontSize + Math.Sign(delta);
            else if ((modifiers & ModifierKeys.Shift) != 0) w.ScrollXTo(w.ScrollX - delta / 120.0 * 6 * Painter.CharWidth, TextRoom);
            else Group.ScrollTo(Group.ScrollY - delta / 120.0 * 3 * Painter.RowHeight);
        }

        protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonUp(e);
            Focus();
            var p = e.GetPosition(this);
            HitTest(p, out var s, out var row);
            if (s.Kind == SegmentKind.Change) w.Activate(s.Id, false);
            if (caret == anchor && Lines.Count > 0) { caret = anchor = PositionAt(p); AfterCaret(false); }
            ShowMenu(s, row.Kind == RowKind.Line ? w.AuthorOf(role, row.Line) : null);
            e.Handled = true;
        }

        void ShowMenu(Segment s, LineCommit author)
        {
            var items = new List<UIElement>();
            if (s.Kind == SegmentKind.Change && !w.ReadOnly)
            {
                foreach (var side in new[] { w.LeftSide, w.RightSide })
                    if (s.Touches(side)) items.Add(Ui.MenuItem(Strings.T("use", w.Name(side)), () => { w.Activate(s.Id, false); w.UseSide(side); }, null, s.Takes(side)));
                if (s.IsConflict) items.Add(Ui.MenuItem(Strings.T("use.both"), () => w.Decide(s.Id, w.LeftSide == Side.Current ? Choice.CurrentIncoming : Choice.IncomingCurrent)));
                items.Add(Ui.MenuItem(Strings.T("cmd.accept-base"), () => w.Decide(s.Id, Choice.Base)));
                if (s.IsConflict && !s.IsUnresolved) items.Add(Ui.MenuItem(Strings.T("cmd.reset"), () => w.Decide(s.Id, Choice.Unresolved)));
                items.Add(Ui.Box(new FrameworkElement { Height = 1 }, t => t.Border, null, null, 0, null));
                ((FrameworkElement)items[items.Count - 1]).Margin = new Thickness(4, 4, 4, 4);
            }
            bool selection = caret != anchor;
            if (Editable) items.Add(Ui.MenuItem(Strings.T("cut"), Cut, "Ctrl+X", false, selection));
            items.Add(Ui.MenuItem(Strings.T("copy"), Copy, "Ctrl+C", false, selection));
            if (Editable) items.Add(Ui.MenuItem(Strings.T("paste"), Paste, "Ctrl+V"));
            items.Add(Ui.MenuItem(Strings.T("select.all"), SelectAll, "Ctrl+A"));
            if (author != null) items.Add(Ui.MenuItem(Strings.T("author.menu", author.ShortSha, author.Author), () => CopyHash(author)));
            if (role == Role.Result)
            {
                items.Add(Ui.MenuItem(Strings.T("undo"), () => w.Document.Undo(), "Ctrl+Z", false, w.Document.CanUndo));
                items.Add(Ui.MenuItem(Strings.T("redo"), () => w.Document.Redo(), "Ctrl+Y", false, w.Document.CanRedo));
            }
            Ui.Drop(this, Ui.Column(0, items.ToArray()), atMouse: true);
        }

        // ---- Keyboard ----

        protected override void OnTextInput(TextCompositionEventArgs e)
        {
            base.OnTextInput(e);
            // Text typed with a button of the card focused bubbles up here, but it is not meant for the result.
            if (e.OriginalSource != this || !Editable || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == ModifierKeys.Control) return;
            Insert(e.Text, true);
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.OriginalSource != this || e.Handled) return;
            e.Handled = Press(e.Key, Keyboard.Modifiers);
        }

        /// <summary>Editing and navigation keys. Returns false for keys that mean nothing here.</summary>
        public bool Press(Key key, ModifierKeys modifiers)
        {
            bool ctrl = (modifiers & ModifierKeys.Control) != 0, shift = (modifiers & ModifierKeys.Shift) != 0;
            if ((modifiers & ModifierKeys.Alt) != 0) return false;
            if (ctrl)
                switch (key)
                {
                    case Key.A: SelectAll(); return true;
                    case Key.C:
                    case Key.Insert: Copy(); return true;
                    case Key.X: Cut(); return true;
                    case Key.V: Paste(); return true;
                    case Key.Up: Group.ScrollTo(Group.ScrollY - Painter.RowHeight); return true;
                    case Key.Down: Group.ScrollTo(Group.ScrollY + Painter.RowHeight); return true;
                }
            if (!Editable && !shift)
            {
                // Without a caret the arrows just scroll.
                double page = Math.Max(Painter.RowHeight, ActualHeight - Painter.RowHeight * 2);
                switch (key)
                {
                    case Key.Up: Group.ScrollTo(Group.ScrollY - Painter.RowHeight); return true;
                    case Key.Down: Group.ScrollTo(Group.ScrollY + Painter.RowHeight); return true;
                    case Key.PageUp: Group.ScrollTo(Group.ScrollY - page); return true;
                    case Key.PageDown: Group.ScrollTo(Group.ScrollY + page); return true;
                    case Key.Home: Group.ScrollTo(0); return true;
                    case Key.End: Group.ScrollTo(double.MaxValue); return true;
                    case Key.Left: w.ScrollXTo(w.ScrollX - Painter.CharWidth * 4, TextRoom); return true;
                    case Key.Right: w.ScrollXTo(w.ScrollX + Painter.CharWidth * 4, TextRoom); return true;
                }
                return false;
            }
            if (Lines.Count == 0 && key != Key.Enter) return false;
            string line = Lines.Count > 0 ? Lines[caret.Line] : "";
            switch (key)
            {
                case Key.Left:
                    if (!shift && !ctrl && caret != anchor) { Move(caret < anchor ? caret : anchor, false); return true; }
                    Move(caret.Column == 0 ? (caret.Line == 0 ? caret : new TextPos(caret.Line - 1, Lines[caret.Line - 1].Length)) : new TextPos(caret.Line, ctrl ? WordStep(line, caret.Column, -1) : LinePainter.Snap(line, caret.Column - 1)), shift);
                    return true;
                case Key.Right:
                    if (!shift && !ctrl && caret != anchor) { Move(caret < anchor ? anchor : caret, false); return true; }
                    Move(caret.Column >= line.Length ? (caret.Line + 1 >= Lines.Count ? caret : new TextPos(caret.Line + 1, 0)) : new TextPos(caret.Line, ctrl ? WordStep(line, caret.Column, 1) : NextIndex(line, caret.Column)), shift);
                    return true;
                case Key.Up: MoveLines(-1, shift); return true;
                case Key.Down: MoveLines(1, shift); return true;
                case Key.PageUp: Page(-1, shift); return true;
                case Key.PageDown: Page(1, shift); return true;
                case Key.Home:
                    int indent = line.Length - line.TrimStart().Length;
                    Move(ctrl ? new TextPos(0, 0) : new TextPos(caret.Line, caret.Column == indent ? 0 : indent), shift);
                    return true;
                case Key.End: Move(ctrl ? new TextPos(Lines.Count - 1, Lines[Lines.Count - 1].Length) : new TextPos(caret.Line, line.Length), shift); return true;
            }
            if (!Editable) return false;
            switch (key)
            {
                case Key.Z when ctrl: if (shift) w.Document.Redo(); else w.Document.Undo(); ShowCaretInView(); return true;
                case Key.Y when ctrl: w.Document.Redo(); ShowCaretInView(); return true;
                case Key.Insert when shift: Paste(); return true;
                case Key.Delete when shift: Cut(); return true;
                case Key.Back: Erase(-1, ctrl); return true;
                case Key.Delete: Erase(1, ctrl); return true;
                case Key.Tab when !ctrl: Tab(shift); return true;
                case Key.Enter when !ctrl:
                    string lead = line.Substring(0, Math.Min(line.Length - line.TrimStart().Length, caret.Column));
                    Insert("\n" + lead, false);
                    return true;
            }
            return false;
        }

        static int NextIndex(string line, int column) => column + (column + 1 < line.Length && char.IsSurrogatePair(line[column], line[column + 1]) ? 2 : 1);

        static int Kind(char ch) => char.IsWhiteSpace(ch) ? 0 : char.IsLetterOrDigit(ch) || ch == '_' || ch == '%' ? 1 : 2;

        static int WordStep(string line, int column, int direction)
        {
            if (direction < 0)
            {
                while (column > 0 && Kind(line[column - 1]) == 0) column--;
                if (column > 0) for (int kind = Kind(line[column - 1]); column > 0 && Kind(line[column - 1]) == kind;) column--;
                return column;
            }
            if (column < line.Length) for (int kind = Kind(line[column]); column < line.Length && Kind(line[column]) == kind;) column++;
            while (column < line.Length && Kind(line[column]) == 0) column++;
            return column;
        }

        static int WordEdge(string line, int column, int direction)
        {
            if (line.Length == 0) return 0;
            int kind = Kind(line[Math.Min(column, line.Length - 1)]);
            if (direction < 0) while (column > 0 && Kind(line[column - 1]) == kind) column--;
            else while (column < line.Length && Kind(line[column]) == kind) column++;
            return column;
        }

        void Move(TextPos pos, bool extend)
        {
            w.Document.BreakTyping();
            caret = Clamp(pos);
            if (!extend) anchor = caret;
            desiredX = -1;
            AfterCaret(true);
        }

        void MoveLines(int delta, bool extend)
        {
            if (desiredX < 0) desiredX = Painter.X(Lines[caret.Line], caret.Column);
            double keep = desiredX;
            int target = caret.Line + delta;
            if (target < 0) Move(new TextPos(0, 0), extend);
            else if (target >= Lines.Count) Move(new TextPos(Lines.Count - 1, Lines[Lines.Count - 1].Length), extend);
            else Move(new TextPos(target, Painter.IndexAt(Lines[target], keep)), extend);
            desiredX = keep;
        }

        void Page(int direction, bool extend)
        {
            int rows = Math.Max(1, (int)(ActualHeight / Painter.RowHeight) - 2);
            Group.ScrollTo(Group.ScrollY + direction * rows * Painter.RowHeight);
            MoveLines(direction * Math.Min(rows, direction < 0 ? Math.Max(1, caret.Line) : Math.Max(1, Lines.Count - 1 - caret.Line)), extend);
        }

        /// <summary>Common tail of every caret change: repaint, tell the status bar, follow with the scroll.</summary>
        void AfterCaret(bool follow)
        {
            if (follow) ShowCaretInView();
            ShowCaret();
            InvalidateVisual();
            CaretMoved?.Invoke();
        }

        void ShowCaretInView()
        {
            if (Lines.Count == 0) return;
            int folded = Group.Map.FoldHiding(role, caret.Line);
            if (folded >= 0) w.Unfold(w.Document.Segments[folded]);
            double y = Group.Map.RowOf(role, caret.Line) * Painter.RowHeight, room = Group.Viewport - (HasBar ? BarHeight : 0);
            if (y < Group.ScrollY) Group.ScrollTo(y);
            else if (y + Painter.RowHeight > Group.ScrollY + room) Group.ScrollTo(y + Painter.RowHeight - room);
            double x = Painter.X(Lines[caret.Line], caret.Column);
            if (x < w.ScrollX) w.ScrollXTo(x - Painter.CharWidth * 4, TextRoom);
            else if (x > w.ScrollX + TextRoom - Painter.CharWidth * 2)
            {
                w.MaxScrollX = Math.Max(w.MaxScrollX, x);
                w.ScrollXTo(x - TextRoom + Painter.CharWidth * 8, TextRoom);
            }
            ShowCaret();
        }

        // ---- Editing ----

        public void SelectAll()
        {
            if (Lines.Count == 0) return;
            anchor = default;
            caret = new TextPos(Lines.Count - 1, Lines[Lines.Count - 1].Length);
            AfterCaret(false);
        }

        public void Select(TextPos from, TextPos to)
        {
            anchor = Clamp(from);
            caret = Clamp(to);
            AfterCaret(true);
        }

        public string SelectedText
        {
            get
            {
                if (caret == anchor) return "";
                var from = caret < anchor ? caret : anchor;
                var to = caret < anchor ? anchor : caret;
                if (from.Line == to.Line) return Lines[from.Line].Substring(from.Column, to.Column - from.Column);
                var text = new StringBuilder(Lines[from.Line].Substring(from.Column));
                for (int i = from.Line + 1; i < to.Line; i++) text.Append('\n').Append(Lines[i]);
                return text.Append('\n').Append(Lines[to.Line], 0, to.Column).ToString();
            }
        }

        void Copy()
        {
            string text = SelectedText;
            if (text.Length > 0) SetClipboard(text.Replace("\n", "\r\n"));
        }

        /// <summary>The clipboard is shared: another program may hold it for a moment.</summary>
        public static void SetClipboard(string text)
        {
            try { Clipboard.SetDataObject(text, true); }
            catch (System.Runtime.InteropServices.ExternalException) { }
        }

        void Cut()
        {
            if (!Editable || caret == anchor) return;
            Copy();
            Insert("", false);
        }

        void Paste()
        {
            if (!Editable) return;
            string text;
            try { text = Clipboard.ContainsText() ? Clipboard.GetText() : null; }
            catch (System.Runtime.InteropServices.ExternalException) { return; }
            if (!string.IsNullOrEmpty(text)) Insert(text, false);
        }

        public void Insert(string text, bool typing)
        {
            if (!Editable) return;
            w.Document.Replace(anchor, caret, text, typing && caret == anchor);
            ShowCaretInView();
        }

        void Erase(int direction, bool word)
        {
            if (caret != anchor) { Insert("", false); return; }
            string line = Lines[caret.Line];
            TextPos other;
            if (direction < 0)
            {
                if (caret.Column > 0) other = new TextPos(caret.Line, word ? WordStep(line, caret.Column, -1) : LinePainter.Snap(line, caret.Column - 1));
                else if (caret.Line > 0 && !w.Document.OpenConflictBetween(caret.Line - 1, caret.Line)) other = new TextPos(caret.Line - 1, Lines[caret.Line - 1].Length);
                else return;
                w.Document.Replace(other, caret, "", !word);
            }
            else
            {
                if (caret.Column < line.Length) other = new TextPos(caret.Line, word ? WordStep(line, caret.Column, 1) : NextIndex(line, caret.Column));
                else if (caret.Line + 1 < Lines.Count && !w.Document.OpenConflictBetween(caret.Line, caret.Line + 1)) other = new TextPos(caret.Line + 1, 0);
                else return;
                w.Document.Replace(caret, other, "");
            }
            ShowCaretInView();
        }

        void Tab(bool remove)
        {
            var from = caret < anchor ? caret : anchor;
            var to = caret < anchor ? anchor : caret;
            bool tabs = Lines.Any(l => l.Length > 0 && l[0] == '\t') || !Lines.Any(l => l.StartsWith("  "));
            string unit = tabs ? "\t" : new string(' ', Painter.TabSize);
            if (from.Line == to.Line && !remove) { Insert(unit, false); return; }

            int last = to.Column == 0 && to.Line > from.Line ? to.Line - 1 : to.Line;
            var changed = new List<string>();
            for (int i = from.Line; i <= last; i++)
            {
                string line = Lines[i];
                if (!remove) line = line.Length == 0 ? line : unit + line;
                else if (line.StartsWith("\t")) line = line.Substring(1);
                else line = line.Substring(Math.Min(Painter.TabSize, line.Length - line.TrimStart(' ').Length));
                changed.Add(line);
            }
            var end = new TextPos(last, changed[changed.Count - 1].Length);
            w.Document.ReplaceLines(from.Line, last - from.Line + 1, changed.ToArray(), caret, end);
            anchor = new TextPos(from.Line, 0);
            caret = end;
            AfterCaret(true);
        }

        // ---- Accessibility ----

        protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

        /// <summary>Exposes the panel as a text field, so screen readers and UI automation can read it.</summary>
        sealed class Peer : FrameworkElementAutomationPeer, IValueProvider
        {
            readonly CodePane pane;
            public Peer(CodePane pane) : base(pane) { this.pane = pane; }
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
            protected override string GetClassNameCore() => nameof(CodePane);
            public override object GetPattern(PatternInterface pattern) => pattern == PatternInterface.Value ? this : base.GetPattern(pattern);
            public bool IsReadOnly => !pane.Editable;
            public string Value => string.Join("\n", pane.Lines);
            public void SetValue(string value)
            {
                if (IsReadOnly) throw new InvalidOperationException("read only");
                pane.SelectAll();
                pane.Insert(value ?? "", false);
            }
        }
    }
}
