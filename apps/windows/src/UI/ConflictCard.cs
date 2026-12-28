using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Conflictz.Engine;

namespace Conflictz.UI
{
    /// <summary>Stands in the result where a decision is missing: says what happened and offers the answers.</summary>
    public sealed class ConflictCard : Panel
    {
        readonly Workspace w;
        readonly int id;
        readonly FlatButton left, right, both, edit, combine;
        string title = "", reason = "";

        const string CombineIcon = "\uE8FB";

        public double DesiredHeight = 80;

        public ConflictCard(Workspace workspace, int id)
        {
            w = workspace;
            this.id = id;
            left = new FlatButton("", "\uE72B", ButtonKind.Tinted, () => w.Toggle(id, w.LeftSide), null, "use-left") { Tone = () => SideColor(w.LeftSide) };
            right = new FlatButton("", "\uE72A", ButtonKind.Tinted, () => w.Toggle(id, w.RightSide), null, "use-right") { Tone = () => SideColor(w.RightSide), IconAfter = true };
            both = new FlatButton(Strings.T("use.both"), null, ButtonKind.Plain, () => w.Decide(id, w.LeftSide == Side.Current ? Choice.CurrentIncoming : Choice.IncomingCurrent), null, "use-both");
            edit = new FlatButton(Strings.T("use.hand"), null, ButtonKind.Plain, Edit, Strings.T("use.hand.tip"), "use-hand");
            combine = new FlatButton(Strings.T("use.combine"), CombineIcon, ButtonKind.Primary, () => w.Decide(id, Choice.Combined), null, "use-suggestion");
            foreach (var button in new[] { left, right, both, edit, combine }) Children.Add(button);

        }

        protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            w.Activate(id, false);
            e.Handled = true;
        }

        void Edit()
        {
            var pane = Parent as CodePane;
            w.EditByHand(id);
            pane?.Focus();
        }

        static Color SideColor(Side side) => side == Side.Current ? Theme.Current.Ours : Theme.Current.Theirs;

        Segment Segment => w.Document.Segments[w.Document.IndexOf(id)];

        public void Update()
        {
            var s = Segment;
            left.Tip(Strings.T("use", w.Name(w.LeftSide)));
            right.Tip(Strings.T("use", w.Name(w.RightSide)));
            foreach (var button in new[] { both, edit, combine }) button.Small = w.CompactCards;
            if (!w.CompactCards) { both.Text = Strings.T("use.both"); combine.Icon = CombineIcon; both.Tight = edit.Tight = combine.Tight = false; }
            title = Strings.T("nav.conflict", w.ConflictNumber(id), w.Document.ConflictCount);
            reason = w.Reason(s);
            combine.Visibility = s.Suggested != null ? Visibility.Visible : Visibility.Collapsed;
            combine.Text = Strings.T(s.Suggestion == SuggestionKind.Combine ? "use.combine" : "suggestion");
            InvalidateMeasure();
            InvalidateVisual();
        }

        double Line => w.Painter.RowHeight;

        const double Edge = 10, Gap = 6;
        double ButtonsTop => 5 + Line + 3;
        double ButtonHeight => Math.Round(Theme.Current.UiSize * 2.3);

        bool Suggests => combine.Visibility == Visibility.Visible;

        /// <summary>One slot per button. Names shrink before anything is left out.</summary>
        Rect[] Slots(double width)
        {
            double room = width - Edge * 2, y = ButtonsTop, height = ButtonHeight;
            double extras = both.NaturalWidth + edit.NaturalWidth + Gap * 2;
            double sides = Math.Max(40, w.CompactCards ? room : room - extras) - Gap;
            double half = sides / 2;
            // "Usar " goes first when space is short: the arrow and the color already say it.
            left.Text = Strings.T("use", w.Name(w.LeftSide));
            right.Text = Strings.T("use", w.Name(w.RightSide));
            if (left.NaturalWidth + right.NaturalWidth > sides)
            {
                left.Text = Fit(left, w.Name(w.LeftSide), half);
                right.Text = Fit(right, w.Name(w.RightSide), half);
            }
            double a = left.NaturalWidth, b = right.NaturalWidth;
            if (a + b > sides)
            {
                if (a <= half) b = sides - a; else if (b <= half) a = sides - b; else a = b = half;
            }
            var slots = new Rect[5];
            slots[0] = new Rect(Edge, y, a, height);
            slots[1] = new Rect(Edge + a + Gap, y, b, height);
            if (!w.CompactCards)
            {
                double x = Edge + a + b + Gap * 2;
                slots[2] = new Rect(x, y, both.NaturalWidth, height);
                slots[3] = new Rect(x + both.NaturalWidth + Gap, y, edit.NaturalWidth, height);
                slots[4] = new Rect(Edge, y + height + Gap, Math.Min(room, combine.NaturalWidth), height);
                return slots;
            }
            y += height + Gap;
            both.Text = Strings.T("use.both");
            combine.Icon = CombineIcon;
            both.Tight = edit.Tight = combine.Tight = false;
            if (CompactWidth() > room) both.Text = Strings.T("use.both.short");
            if (CompactWidth() > room) combine.Icon = null;
            if (CompactWidth() > room) both.Tight = edit.Tight = combine.Tight = true;
            double first = Suggests ? combine.NaturalWidth + Gap : 0, total = first + both.NaturalWidth + Gap + edit.NaturalWidth, scale = Math.Min(1, room / total);
            slots[4] = new Rect(Edge, y, Suggests ? combine.NaturalWidth * scale : 0, height);
            slots[2] = new Rect(Edge + first * scale, y, both.NaturalWidth * scale, height);
            slots[3] = new Rect(Edge + (first + both.NaturalWidth + Gap) * scale, y, edit.NaturalWidth * scale, height);
            return slots;
        }

        double CompactWidth() => (Suggests ? combine.NaturalWidth + Gap : 0) + both.NaturalWidth + Gap + edit.NaturalWidth;

        static string Fit(FlatButton button, string name, double room)
        {
            button.Text = Strings.T("use", name);
            return button.NaturalWidth <= room ? button.Text : name;
        }

        protected override Size MeasureOverride(Size size)
        {
            var slots = Slots(size.Width);
            for (int i = 0; i < slots.Length; i++) InternalChildren[i].Measure(slots[i].Size);
            return size;
        }

        protected override Size ArrangeOverride(Size size)
        {
            var slots = Slots(size.Width);
            for (int i = 0; i < slots.Length; i++) InternalChildren[i].Arrange(slots[i]);
            return size;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var theme = Theme.Current;
            var box = new Rect(0.5, 0.5, Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1));
            dc.DrawRoundedRectangle(theme.Brush(theme.Surface), Ui.Pen(Theme.Mix(theme.Danger, theme.Surface, w.ActiveId == id ? 0.9 : 0.4)), box, 6, 6);
            var head = Ui.Text(this, title, theme.UiSize, theme.Danger, true);
            dc.DrawText(head, new Point(10, 5));
            var why = Ui.Text(this, reason, theme.UiSize - 1, theme.Dim);
            why.MaxTextWidth = Math.Max(1, ActualWidth - head.Width - 34);
            why.MaxLineCount = 1;
            why.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(why, new Point(head.Width + 20, 6));

            var s = Segment;
            if (s.Suggested == null) return;
            double x = w.CompactCards ? Edge : Edge + combine.ActualWidth + 8, y = ButtonsTop + (ButtonHeight + Gap) * (w.CompactCards ? 2 : 1);
            var preview = s.Suggested.Take(Workspace.PreviewLines).ToList();
            var area = new Rect(x, y, Math.Max(0, ActualWidth - x - Edge), Math.Max(w.CompactCards ? 0 : ButtonHeight, preview.Count * Line + 6));
            dc.DrawRoundedRectangle(theme.Brush(theme.Tint(theme.Manual, 0.08)), null, area, 4, 4);
            dc.PushClip(new RectangleGeometry(area));
            int indent = preview.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
            for (int i = 0; i < preview.Count; i++)
                w.Painter.Draw(dc, preview[i].Length >= indent ? preview[i].Substring(indent) : preview[i], 0, new Point(x + 8, y + (area.Height - preview.Count * Line) / 2 + i * Line));
            dc.Pop();
        }
    }
}
