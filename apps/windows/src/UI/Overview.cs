using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Conflictz.Engine;

namespace Conflictz.UI
{
    /// <summary>Vertical scrollbar that is also a map: every change of the file at its height, open conflicts on top.</summary>
    public sealed class OverviewBar : FrameworkElement
    {
        readonly Workspace w;
        readonly PaneGroup group;
        double grab = -1;

        public OverviewBar(Workspace workspace, PaneGroup group)
        {
            w = workspace;
            this.group = group;
            Width = 16;
            Loaded += (s, e) => { w.Updated += InvalidateVisual; group.Scrolled += InvalidateVisual; };
            Unloaded += (s, e) => { w.Updated -= InvalidateVisual; group.Scrolled -= InvalidateVisual; };
        }

        double Total => (group.Map.Rows + 1) * group.RowHeight;
        double Factor => ActualHeight / Math.Max(Total, group.Viewport);

        Rect Thumb
        {
            get
            {
                double height = Math.Max(24, group.Viewport * Factor);
                double travel = ActualHeight - height;
                return new Rect(0, group.MaxScroll > 0 ? travel * group.ScrollY / group.MaxScroll : 0, ActualWidth, Math.Max(0, Math.Min(ActualHeight, height)));
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            var theme = Theme.Current;
            dc.DrawRectangle(theme.Brush(theme.Header), null, new Rect(RenderSize));
            if (group.Map == null) return;
            if (group.MaxScroll > 0) dc.DrawRectangle(theme.Brush(Theme.Mix(theme.Dim, theme.Header, grab >= 0 ? 0.42 : IsMouseOver ? 0.34 : 0.24)), null, Thumb);
            var segments = w.Document.Segments;
            foreach (bool conflicts in new[] { false, true })
                for (int i = 0; i < segments.Length; i++)
                {
                    var s = segments[i];
                    if (s.Kind == SegmentKind.Stable || s.IsConflict != conflicts) continue;
                    double y = group.Map.FirstRow(i) * group.RowHeight * Factor, height = Math.Max(conflicts ? 4 : 2, group.Map.RowCount(i) * group.RowHeight * Factor);
                    var color = s.IsUnresolved ? theme.Danger : s.IsConflict ? theme.Ok : s.Kind == SegmentKind.Manual ? theme.Manual :
                        s.Change == ChangeKind.CurrentOnly ? theme.Ours : s.Change == ChangeKind.IncomingOnly ? theme.Theirs : theme.Dim;
                    dc.DrawRectangle(theme.Brush(conflicts ? color : Theme.Mix(color, theme.Header, 0.7)), null, new Rect(conflicts ? 2 : 5, Math.Min(y, ActualHeight - height), conflicts ? ActualWidth - 4 : ActualWidth - 10, height));
                }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            double y = e.GetPosition(this).Y;
            grab = Thumb.Contains(new Point(1, y)) ? y - Thumb.Y : Thumb.Height / 2;
            CaptureMouse();
            Drag(y);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (grab >= 0) Drag(e.GetPosition(this).Y); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { base.OnMouseLeftButtonUp(e); ReleaseMouseCapture(); }
        protected override void OnLostMouseCapture(MouseEventArgs e) { base.OnLostMouseCapture(e); grab = -1; InvalidateVisual(); }
        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }
        protected override void OnMouseWheel(MouseWheelEventArgs e) { base.OnMouseWheel(e); group.ScrollTo(group.ScrollY - e.Delta / 120.0 * 3 * group.RowHeight); e.Handled = true; }

        void Drag(double y)
        {
            double travel = ActualHeight - Thumb.Height;
            group.ScrollTo(travel <= 0 ? 0 : (y - grab) / travel * group.MaxScroll);
            InvalidateVisual();
        }
    }

    /// <summary>The conflicts (or every change) with their first line of code, one click away.</summary>
    public sealed class ChangeList : FrameworkElement
    {
        readonly Workspace w;
        List<Segment> items = new List<Segment>();
        Segment[] listed;
        bool listedAll;
        double scroll;
        int hover = -1, shown = int.MinValue;

        public ChangeList(Workspace workspace)
        {
            w = workspace;
            ClipToBounds = true;
            Focusable = false;
            System.Windows.Automation.AutomationProperties.SetAutomationId(this, "change-list");
            Loaded += (s, e) => { w.Updated += Refresh; Refresh(); };
            Unloaded += (s, e) => w.Updated -= Refresh;
        }

        double RowHeight => Math.Round(Theme.Current.UiSize * 3.5);
        double MaxScroll => Math.Max(0, items.Count * RowHeight - ActualHeight);

        /// <summary>The list may be hidden while the document changes, so it checks before every use instead of trusting events.</summary>
        void Collect()
        {
            if (ReferenceEquals(listed, w.Document.Segments) && listedAll == w.Settings.ListAllChanges) return;
            listed = w.Document.Segments;
            listedAll = w.Settings.ListAllChanges;
            items = listed.Where(s => s.IsConflict || (listedAll && s.Kind != SegmentKind.Stable)).ToList();
        }

        void Refresh()
        {
            Collect();
            int active = items.FindIndex(s => s.Id >= 0 && s.Id == w.ActiveId);
            if (active >= 0 && w.ActiveId != shown)
            {
                if (active * RowHeight < scroll) scroll = active * RowHeight;
                else if ((active + 1) * RowHeight > scroll + ActualHeight) scroll = (active + 1) * RowHeight - ActualHeight;
            }
            shown = w.ActiveId;
            scroll = Math.Max(0, Math.Min(MaxScroll, scroll));
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size available) => new Size(double.IsInfinity(available.Width) ? 200 : available.Width, double.IsInfinity(available.Height) ? 200 : available.Height);

        /// <summary>First meaningful line of whatever the change is about.</summary>
        string Snippet(Segment s, out int line)
        {
            var input = w.Document.Input;
            int index = Array.IndexOf(w.Document.Segments, s);
            // The line in the result, which does not jump when the conflict gets settled.
            line = w.Document.ResultStart(index);
            if (s.Kind == SegmentKind.Manual) return w.Document.ResultLines(index).FirstOrDefault(l => l.Trim().Length > 0)?.Trim();
            foreach (var lines in new[] { w.Document.ResultLines(index), input.SideLines(s, w.LeftSide), input.SideLines(s, w.RightSide), input.BaseLines(s) })
            {
                string first = lines.FirstOrDefault(l => l.Trim().Length > 0);
                if (first != null) return first.Trim();
            }
            return null;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var theme = Theme.Current;
            Collect();
            dc.DrawRectangle(theme.Brush(theme.Surface), null, new Rect(RenderSize));
            if (items.Count == 0)
            {
                bool none = w.Document.Segments.All(s => s.Kind == SegmentKind.Stable);
                var text = Ui.Text(this, Strings.T(none ? "list.nochanges" : "list.empty"), theme.UiSize, theme.Dim);
                text.MaxTextWidth = Math.Max(1, ActualWidth - 24);
                dc.DrawText(text, new Point(12, 12));
                return;
            }
            for (int i = (int)(scroll / RowHeight); i < items.Count && i * RowHeight < scroll + ActualHeight; i++)
            {
                var s = items[i];
                double y = i * RowHeight - scroll;
                bool active = s.Id >= 0 && s.Id == w.ActiveId;
                if (active || hover == i)
                    dc.DrawRectangle(theme.Brush(Theme.Mix(active ? theme.Accent : theme.Dim, theme.Surface, active ? 0.13 : 0.08)), null, new Rect(0, y, ActualWidth, RowHeight));
                if (active) dc.DrawRectangle(theme.Brush(theme.Accent), null, new Rect(0, y, 3, RowHeight));

                var tone = s.IsUnresolved ? theme.Danger : s.IsConflict ? theme.Ok : s.Kind == SegmentKind.Manual ? theme.Manual : s.Change == ChangeKind.CurrentOnly ? theme.Ours : s.Change == ChangeKind.IncomingOnly ? theme.Theirs : theme.Dim;
                var center = new Point(19, y + RowHeight * 0.32);
                if (s.IsConflict && !s.IsUnresolved) Ui.DrawCheck(dc, new Rect(center.X - 7, center.Y - 7, 14, 14), true, tone);
                else dc.DrawEllipse(theme.Brush(tone), null, center, 4.5, 4.5);

                string snippet = Snippet(s, out int line);
                var head = Ui.Text(this, s.ResultCount == 0 && !s.IsUnresolved && line >= w.Document.Lines.Count - 1 ? Strings.T("list.end") : Strings.T("list.line", line + 1), theme.UiSize, theme.Text, s.IsUnresolved);
                dc.DrawText(head, new Point(34, y + RowHeight * 0.32 - head.Height / 2));
                var note = Ui.Text(this, w.ChoiceText(s), theme.UiSize - 1.5, s.IsUnresolved ? theme.Danger : theme.Dim);
                double room = ActualWidth - 34 - head.Width - 22;
                if (room > 30)
                {
                    note.MaxTextWidth = room;
                    note.MaxLineCount = 1;
                    note.Trimming = TextTrimming.CharacterEllipsis;
                    dc.DrawText(note, new Point(ActualWidth - 10 - Math.Min(room, note.WidthIncludingTrailingWhitespace), y + RowHeight * 0.32 - note.Height / 2));
                }
                if (snippet == null)
                {
                    var blank = Ui.Text(this, Strings.T("list.blank"), theme.UiSize - 1.5, theme.Dim);
                    dc.DrawText(blank, new Point(34, y + RowHeight * 0.72 - blank.Height / 2));
                    continue;
                }
                dc.PushClip(new RectangleGeometry(new Rect(34, y, Math.Max(0, ActualWidth - 44), RowHeight)));
                using (var code = CodeText.Layout((snippet.Length > 200 ? snippet.Substring(0, 200) : snippet).Replace('\t', ' '), theme.Brush(theme.Dim), null, Ui.Scale(this), theme.UiSize - 1.5))
                    code.Draw(dc, new Point(34, Math.Round(y + RowHeight * 0.72 - code.Height / 2)), System.Windows.Media.TextFormatting.InvertAxes.None);
                dc.Pop();
            }
            if (MaxScroll > 0)
            {
                double height = Math.Max(20, ActualHeight * ActualHeight / (items.Count * RowHeight));
                dc.DrawRoundedRectangle(theme.Brush(Theme.Mix(theme.Dim, theme.Surface, 0.35)), null, new Rect(ActualWidth - 6, (ActualHeight - height) * scroll / MaxScroll, 4, height), 2, 2);
            }
        }

        int IndexAt(Point p)
        {
            Collect();
            int index = (int)((p.Y + scroll) / RowHeight);
            return index >= 0 && index < items.Count ? index : -1;
        }

        public void Press(Point p)
        {
            int index = IndexAt(p);
            if (index < 0) return;
            var s = items[index];
            if (s.Id >= 0) { w.Activate(s.Id, true); return; }
            int at = Array.IndexOf(w.Document.Segments, s);
            w.Main.Reveal(w.Main.Map.FirstRow(at), 1, 0.3);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { base.OnMouseLeftButtonDown(e); Press(e.GetPosition(this)); e.Handled = true; }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int now = IndexAt(e.GetPosition(this)); if (now != hover) { hover = now; Cursor = now >= 0 ? Cursors.Hand : null; InvalidateVisual(); } }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); hover = -1; InvalidateVisual(); }
        protected override void OnMouseWheel(MouseWheelEventArgs e) { base.OnMouseWheel(e); scroll = Math.Max(0, Math.Min(MaxScroll, scroll - e.Delta / 120.0 * RowHeight * 2)); InvalidateVisual(); e.Handled = true; }
        protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); Refresh(); }
    }
}
