using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;

namespace Conflictz.UI
{
    /// <summary>Turns lines of code into cached drawings and maps characters to pixels and back.</summary>
    public sealed class LinePainter
    {
        /// <summary>Minified files have lines nobody reads to the end; drawing them whole would stall scrolling.</summary>
        const int MaxDrawn = 4000;

        readonly Dictionary<(string, int), Drawing> cache = new Dictionary<(string, int), Drawing>();
        readonly Dictionary<string, double[]> measured = new Dictionary<string, double[]>();
        readonly Dictionary<int, Drawing> numbers = new Dictionary<int, Drawing>();
        readonly List<TokenRun> runs = new List<TokenRun>();
        readonly GlyphTypeface glyphs;
        readonly double scale;

        public Highlighter Highlighter { get; }
        public int TabSize { get; }
        public bool ShowWhitespace { get; }
        public double CharWidth { get; }
        public double RowHeight { get; }
        readonly double offset;

        public LinePainter(Highlighter language, int tabSize, bool showWhitespace, double scale)
        {
            Highlighter = language;
            TabSize = tabSize;
            ShowWhitespace = showWhitespace;
            this.scale = scale;
            var theme = Theme.Current;
            theme.CodeFace.TryGetGlyphTypeface(out glyphs);
            using (var sample = Layout(new string('0', 100)))
            {
                CharWidth = sample.WidthIncludingTrailingWhitespace / 100;
                double height = Math.Max(sample.Height + 3, theme.CodeSize * 1.45);
                RowHeight = Math.Ceiling(height * scale) / scale;
                offset = Math.Round((RowHeight - sample.Height) / 2 * scale) / scale;
            }
        }

        TextLine Layout(string text, Brush brush = null, List<ColorRun> colors = null) => CodeText.Layout(text, brush ?? Brushes.Black, colors, scale);

        // ---- Characters and columns ----

        /// <summary>Position of a character once tabs are expanded.</summary>
        public int Column(string line, int index)
        {
            int column = 0;
            for (int i = 0; i < index && i < line.Length; i++) column += line[i] == '\t' ? TabSize - column % TabSize : 1;
            return column;
        }

        public double X(string line, int index)
        {
            var positions = Measured(line);
            return positions != null ? positions[Math.Min(index, positions.Length - 1)] : Column(line, index) * CharWidth;
        }

        /// <summary>Character boundary nearest to a horizontal position; never splits a surrogate pair.</summary>
        public int IndexAt(string line, double x)
        {
            var positions = Measured(line);
            int column = 0;
            double left = 0;
            for (int i = 0; i < line.Length; i++)
            {
                double right;
                if (positions != null) right = positions[i + 1];
                else
                {
                    column += line[i] == '\t' ? TabSize - column % TabSize : 1;
                    right = column * CharWidth;
                }
                if (x < (left + right) / 2) return Snap(line, i);
                left = right;
            }
            return line.Length;
        }

        public static int Snap(string line, int index) =>
            index > 0 && index < line.Length && char.IsLowSurrogate(line[index]) && char.IsHighSurrogate(line[index - 1]) ? index - 1 : index;

        public double Width(string line) => X(line, line.Length);

        /// <summary>Null when every character sits on the grid, which is nearly always.</summary>
        double[] Measured(string line)
        {
            bool plain = true;
            foreach (char ch in line)
                if (ch >= 0x300 && (ch >= 0x1100 || CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark || glyphs == null || !glyphs.CharacterToGlyphMap.ContainsKey(ch))) { plain = false; break; }
            if (plain || line.Length > 1000) return null;
            if (measured.TryGetValue(line, out var positions)) return positions;
            positions = new double[line.Length + 1];
            string display = Expand(line);
            for (int i = 1; i <= line.Length; i++)
                positions[i] = i < line.Length && char.IsLowSurrogate(line[i])
                    ? positions[i - 1]
                    : WidthOf(display.Substring(0, Column(line, i)));
            if (measured.Count > 2000) measured.Clear();
            return measured[line] = positions;
        }

        double WidthOf(string text)
        {
            using (var layout = Layout(text)) return layout.WidthIncludingTrailingWhitespace;
        }

        string Expand(string line)
        {
            var text = new System.Text.StringBuilder(line.Length + 16);
            foreach (char ch in line)
            {
                if (ch == '\t')
                {
                    int width = TabSize - text.Length % TabSize;
                    text.Append(ShowWhitespace ? '→' : ' ').Append(' ', width - 1);
                }
                else if (ch == ' ') text.Append(ShowWhitespace ? '·' : ' ');
                else text.Append(char.IsControl(ch) ? '¤' : ch);
                if (text.Length > MaxDrawn) { text.Append('…'); break; }
            }
            return text.ToString();
        }

        // ---- Drawing ----

        public void Draw(DrawingContext context, string line, int state, Point origin)
        {
            if (line.Length == 0) return;
            if (!cache.TryGetValue((line, state), out var drawing))
            {
                if (cache.Count > 4000) cache.Clear();
                cache[(line, state)] = drawing = Create(line, state);
            }
            Place(context, drawing, origin);
        }

        static void Place(DrawingContext context, Drawing drawing, Point origin)
        {
            var move = new TranslateTransform(origin.X, origin.Y);
            move.Freeze();
            context.PushTransform(move);
            context.DrawDrawing(drawing);
            context.Pop();
        }

        Drawing Create(string line, int state)
        {
            var theme = Theme.Current;
            string display = Expand(line);
            var brushes = new Brush[display.Length];
            runs.Clear();
            Highlighter.Scan(line, state, runs);
            foreach (var run in runs)
            {
                var brush = theme.Brush(ColorOf(run.Kind));
                int end = Math.Min(display.Length, Column(line, run.Start + run.Length));
                for (int i = Column(line, run.Start); i < end; i++) brushes[i] = brush;
            }
            if (ShowWhitespace)
            {
                var faint = theme.Brush(Theme.Mix(theme.Dim, theme.Editor, 0.55));
                for (int i = 0; i < display.Length; i++) if (display[i] == '·' || display[i] == '→') brushes[i] = faint;
            }
            var colors = new List<ColorRun>();
            for (int i = 0; i < brushes.Length;)
            {
                int start = i;
                while (i < brushes.Length && brushes[i] == brushes[start]) i++;
                if (brushes[start] != null) colors.Add(new ColorRun { Start = start, Length = i - start, Brush = brushes[start] });
            }
            return Freeze(display, theme.Brush(theme.Text), colors);
        }

        static Color ColorOf(Token kind)
        {
            var theme = Theme.Current;
            switch (kind)
            {
                case Token.Keyword: return theme.Keyword;
                case Token.String: return theme.String;
                case Token.Comment: return theme.Comment;
                case Token.Number: return theme.Number;
                case Token.Meta: return theme.Meta;
                default: return theme.Text;
            }
        }

        Drawing Freeze(string text, Brush brush, List<ColorRun> colors)
        {
            var group = new DrawingGroup();
            using (var context = group.Open())
            using (var layout = Layout(text, brush, colors)) layout.Draw(context, new Point(0, offset), InvertAxes.None);
            group.Freeze();
            return group;
        }

        /// <summary>A line number, right-aligned to x.</summary>
        public void DrawNumber(DrawingContext context, int number, double right, double y)
        {
            if (!numbers.TryGetValue(number, out var drawing))
            {
                if (numbers.Count > 4000) numbers.Clear();
                numbers[number] = drawing = Freeze(number.ToString(CultureInfo.InvariantCulture), Theme.Current.Brush(Theme.Mix(Theme.Current.Dim, Theme.Current.Editor, 0.8)), null);
            }
            Place(context, drawing, new Point(right - number.ToString(CultureInfo.InvariantCulture).Length * CharWidth, y));
        }
    }
}
