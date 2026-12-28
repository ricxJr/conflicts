using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Conflictz.UI
{
    /// <summary>A theme to pick, shown as a tiny merge in its own colors: two dozen names alone say nothing.</summary>
    public sealed class ThemeCard : FlatButton
    {
        const double CardWidth = 134, PreviewHeight = 66;

        public readonly string Id;
        /// <summary>Asked at paint time, so the custom one follows its colors. Two themes share the preview, half each.</summary>
        readonly Func<Theme[]> themes;

        public ThemeCard(string id, string title, Func<Theme[]> themes, Action click) : base(title, null, ButtonKind.Quiet, click, null, "theme-" + id)
        {
            Id = id;
            this.themes = themes;
            Margin = new Thickness(0, 0, 8, 10);
            Cursor = Cursors.Hand;
        }

        FormattedText Label(Color color) => Ui.Text(this, Text, Theme.Current.UiSize - 1, color, Active);

        protected override Size MeasureOverride(Size available) => new Size(CardWidth, PreviewHeight + 6 + Math.Ceiling(Label(Colors.Black).Height));

        protected override void OnRender(DrawingContext dc)
        {
            var theme = Theme.Current;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            var box = new Rect(1, 1, Math.Max(0, ActualWidth - 2), PreviewHeight - 2);
            var shown = themes();
            dc.PushClip(new RectangleGeometry(box, 6, 6));
            for (int i = 0; i < shown.Length; i++)
            {
                double part = box.Width / shown.Length;
                dc.PushClip(new RectangleGeometry(new Rect(box.X + part * i, box.Y, part, box.Height)));
                Preview(dc, shown[i], box);
                dc.Pop();
            }
            dc.Pop();
            bool hot = IsMouseOver || IsKeyboardFocused;
            var frame = Active ? Ui.Pen(theme.Accent, 2) : hot ? Ui.Pen(theme.Dim, 2) : Ui.Pen(Theme.Mix(theme.Dim, theme.Surface, 0.4));
            dc.DrawRoundedRectangle(null, frame, box, 6, 6);

            var label = Label(Active || hot ? theme.Text : theme.Dim);
            label.MaxTextWidth = Math.Max(1, ActualWidth - 4);
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(label, new Point(2, PreviewHeight + 3));
        }

        /// <summary>Title bar, plain code, a line from each side and a comment, all as strokes.</summary>
        static void Preview(DrawingContext dc, Theme t, Rect box)
        {
            const double bar = 14, row = 12;
            void Stroke(Color color, double x, double y, double width) => dc.DrawRoundedRectangle(t.Brush(color), null, new Rect(box.X + x, y - 2, width, 4), 2, 2);
            dc.DrawRectangle(t.Brush(t.Editor), null, box);
            dc.DrawRectangle(t.Brush(t.Surface), null, new Rect(box.X, box.Y, box.Width, bar));
            dc.DrawRectangle(t.Brush(t.Border), null, new Rect(box.X, box.Y + bar, box.Width, 1));
            double middle = box.Y + bar / 2;
            Stroke(t.Ours, 8, middle, 16); Stroke(t.Theirs, 28, middle, 16); Stroke(t.Accent, box.Width - 30, middle, 22);

            double first = box.Y + bar + 1;
            double Line(int index) => first + row * index + row / 2;
            void Side(Color tone, int index)
            {
                dc.DrawRectangle(t.Brush(t.Tint(tone, 0.16)), null, new Rect(box.X, first + row * index, box.Width, row));
                dc.DrawRectangle(t.Brush(tone), null, new Rect(box.X, first + row * index, 3, row));
            }
            Stroke(t.Keyword, 10, Line(0), 20); Stroke(t.Text, 34, Line(0), 30); Stroke(t.Meta, 68, Line(0), 14);
            Side(t.Ours, 1);
            Stroke(t.Text, 16, Line(1), 24); Stroke(t.String, 44, Line(1), 40);
            Side(t.Theirs, 2);
            Stroke(t.Keyword, 16, Line(2), 14); Stroke(t.Text, 34, Line(2), 26); Stroke(t.Number, 64, Line(2), 12);
            Stroke(t.Comment, 10, Line(3), 66);
        }
    }
}
