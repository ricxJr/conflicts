using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;

namespace Conflictz.UI
{
    public struct ColorRun
    {
        public int Start, Length;
        public Brush Brush;
    }

    /// <summary>
    /// One line of code laid out with ligatures off. Programming fonts draw
    /// "&lt;=" or "!=" as a single symbol, which hides exactly the characters a
    /// merge is about; WPF's simpler FormattedText offers no way to disable that.
    /// </summary>
    public static class CodeText
    {
        [ThreadStatic] static TextFormatter formatter;

        public static TextLine Layout(string text, Brush brush, IReadOnlyList<ColorRun> runs, double scale, double size = 0)
        {
            if (size == 0) size = Theme.Current.CodeSize;
            if (formatter == null) formatter = TextFormatter.Create(TextFormattingMode.Display);
            var source = new Source(text, brush, runs, scale, size);
            return formatter.FormatLine(source, 0, 0, new Paragraph(new Properties(brush, scale, size)), null);
        }

        sealed class Source : TextSource
        {
            readonly string text;
            readonly Brush brush;
            readonly IReadOnlyList<ColorRun> runs;
            readonly double scale, size;

            public Source(string text, Brush brush, IReadOnlyList<ColorRun> runs, double scale, double size)
            {
                this.text = text; this.brush = brush; this.runs = runs; this.scale = scale; this.size = size;
                PixelsPerDip = scale;
            }

            public override TextRun GetTextRun(int index)
            {
                if (index >= text.Length) return new TextEndOfParagraph(1);
                int end = text.Length;
                var color = brush;
                if (runs != null)
                    foreach (var run in runs)
                    {
                        if (run.Start + run.Length <= index) continue;
                        if (run.Start > index) { end = Math.Min(end, run.Start); break; }
                        color = run.Brush;
                        end = Math.Min(end, run.Start + run.Length);
                        break;
                    }
                return new TextCharacters(text, index, end - index, new Properties(color, scale, size));
            }

            public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int limit) =>
                new TextSpan<CultureSpecificCharacterBufferRange>(limit, new CultureSpecificCharacterBufferRange(CultureInfo.InvariantCulture, new CharacterBufferRange(text, 0, limit)));

            public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int index) => index;
        }

        sealed class Paragraph : TextParagraphProperties
        {
            public Paragraph(TextRunProperties defaults) { DefaultTextRunProperties = defaults; }
            public override TextRunProperties DefaultTextRunProperties { get; }
            public override FlowDirection FlowDirection => FlowDirection.LeftToRight;
            public override TextAlignment TextAlignment => TextAlignment.Left;
            public override double LineHeight => 0;
            public override bool FirstLineInParagraph => false;
            public override TextWrapping TextWrapping => TextWrapping.NoWrap;
            public override TextMarkerProperties TextMarkerProperties => null;
            public override double Indent => 0;
        }

        sealed class Properties : TextRunProperties
        {
            public Properties(Brush brush, double scale, double size) { ForegroundBrush = brush; PixelsPerDip = scale; FontRenderingEmSize = size; }
            public override Typeface Typeface => Theme.Current.CodeFace;
            public override double FontRenderingEmSize { get; }
            public override double FontHintingEmSize => FontRenderingEmSize;
            public override TextDecorationCollection TextDecorations => null;
            public override Brush ForegroundBrush { get; }
            public override Brush BackgroundBrush => null;
            public override CultureInfo CultureInfo => CultureInfo.InvariantCulture;
            public override TextEffectCollection TextEffects => null;
            public override TextRunTypographyProperties TypographyProperties => Typography.Plain;
        }

        sealed class Typography : TextRunTypographyProperties
        {
            public static readonly Typography Plain = new Typography();
            public override bool StandardLigatures => false;
            public override bool ContextualLigatures => false;
            public override bool DiscretionaryLigatures => false;
            public override bool HistoricalLigatures => false;
            public override bool ContextualAlternates => false;
            public override bool HistoricalForms => false;
            public override bool Kerning => false;
            public override bool CapitalSpacing => false;
            public override bool CaseSensitiveForms => false;
            public override bool StylisticSet1 => false;
            public override bool StylisticSet2 => false;
            public override bool StylisticSet3 => false;
            public override bool StylisticSet4 => false;
            public override bool StylisticSet5 => false;
            public override bool StylisticSet6 => false;
            public override bool StylisticSet7 => false;
            public override bool StylisticSet8 => false;
            public override bool StylisticSet9 => false;
            public override bool StylisticSet10 => false;
            public override bool StylisticSet11 => false;
            public override bool StylisticSet12 => false;
            public override bool StylisticSet13 => false;
            public override bool StylisticSet14 => false;
            public override bool StylisticSet15 => false;
            public override bool StylisticSet16 => false;
            public override bool StylisticSet17 => false;
            public override bool StylisticSet18 => false;
            public override bool StylisticSet19 => false;
            public override bool StylisticSet20 => false;
            public override bool SlashedZero => false;
            public override bool MathematicalGreek => false;
            public override bool EastAsianExpertForms => false;
            public override FontVariants Variants => FontVariants.Normal;
            public override FontCapitals Capitals => FontCapitals.Normal;
            public override FontNumeralStyle NumeralStyle => FontNumeralStyle.Normal;
            public override FontNumeralAlignment NumeralAlignment => FontNumeralAlignment.Normal;
            public override FontEastAsianWidths EastAsianWidths => FontEastAsianWidths.Normal;
            public override FontEastAsianLanguage EastAsianLanguage => FontEastAsianLanguage.Normal;
            public override FontFraction Fraction => FontFraction.Normal;
            public override int StandardSwashes => 0;
            public override int ContextualSwashes => 0;
            public override int StylisticAlternates => 0;
            public override int AnnotationAlternates => 0;
        }
    }
}
