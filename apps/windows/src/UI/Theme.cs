using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Conflictz.IO;

namespace Conflictz.UI
{
    /// <summary>Colors and fonts in effect. Everything on screen is drawn from here.</summary>
    public sealed class Theme
    {
        public static Theme Current { get; private set; } = new Theme();
        public static event Action Changed;

        public Color Background, Surface, Header, Border, Text, Dim, Accent, Danger, Ok, Warn, Ours, Theirs, Manual, Removed, Editor;
        public Color Keyword, String, Comment, Number, Meta;
        public bool Dark, HighContrast;
        public FontFamily UiFont = DefaultFont;
        public Typeface CodeFace = new Typeface(DefaultFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        public double UiSize = 13, CodeSize = 13;

        /// <summary>
        /// JetBrains Mono, used for the whole app and carried inside it because Windows does not
        /// have it. The NL edition is the same design without ligatures, which would draw "!=" or
        /// "&lt;=" as one symbol.
        /// </summary>
        public const string DefaultFontName = "JetBrains Mono";
        static FontFamily DefaultFont => Embedded.Font;

        /// <summary>On its own so it is ready before the first Theme, which is itself a static field.</summary>
        static class Embedded
        {
            public static readonly FontFamily Font = Load();

            static FontFamily Load()
            {
                // Touching Application registers the pack:// scheme, even before (or without) an instance.
                _ = Application.Current;
                return new FontFamily(new Uri("pack://application:,,,/"), "./fonts/#JetBrains Mono NL, Consolas, Segoe UI");
            }
        }

        static bool IsDefaultFont(string name) => string.IsNullOrWhiteSpace(name) || string.Equals(name.Trim(), DefaultFontName, StringComparison.OrdinalIgnoreCase);

        /// <summary>How wide interface text runs compared with Segoe UI 13, which the layout limits were set for.</summary>
        public double UiUnit { get; private set; } = 1;

        static double WidthOf(FontFamily font, double size) => new FormattedText("Conflito 1 de 2 Inverter lados Salvar e fechar", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, Brushes.Black, null, TextFormattingMode.Display, 1).WidthIncludingTrailingWhitespace;

        /// <summary>Colors a person can override in the custom theme: token in settings.json and which color it sets.</summary>
        public static readonly string[] CustomTokens =
        {
            "bg", "bgElevated", "bgPanelHeader", "border", "text", "textDim", "accent", "current", "incoming", "conflict", "resolved", "warn", "diffRemoved", "editorBg",
        };

        readonly Dictionary<Color, SolidColorBrush> brushes = new Dictionary<Color, SolidColorBrush>();

        public Brush Brush(Color color)
        {
            if (!brushes.TryGetValue(color, out var brush))
            {
                brush = new SolidColorBrush(color);
                brush.Freeze();
                brushes[color] = brush;
            }
            return brush;
        }

        public static Color Mix(Color over, Color under, double amount) => Color.FromRgb(
            (byte)Math.Round(over.R * amount + under.R * (1 - amount)),
            (byte)Math.Round(over.G * amount + under.G * (1 - amount)),
            (byte)Math.Round(over.B * amount + under.B * (1 - amount)));

        /// <summary>The color laid over the editor background, as an opaque color (cheaper to draw than alpha).</summary>
        public Color Tint(Color color, double amount) => Mix(color, Editor, HighContrast ? Math.Min(1, amount * 1.8) : Dark ? amount * 1.25 : amount);

        /// <summary>Background where a panel has no line of its own.</summary>
        public Color Gap(bool changed) => HighContrast ? Hex(changed ? "262626" : "1a1a1a") : Mix(Border, Editor, changed ? 0.34 : 0.22);

        public static Color Hex(string text)
        {
            text = text.TrimStart('#');
            if (text.Length == 3) text = string.Concat(text.Select(c => new string(c, 2)));
            int value = int.Parse(text.Substring(0, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        }

        public static bool TryHex(string text, out Color color)
        {
            color = default;
            string digits = text?.Trim().TrimStart('#') ?? "";
            if ((digits.Length != 6 && digits.Length != 3) || !digits.All(Uri.IsHexDigit)) return false;
            color = Hex(digits);
            return true;
        }

        public static string ToHex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

        static double Luminance(Color c)
        {
            double Channel(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        }

        public static double Contrast(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        /// <summary>Black or white, whichever reads better on the color.</summary>
        public static Color On(Color color) => Contrast(Colors.White, color) >= 4.0 ? Colors.White : Hex("111318");

        public static void Apply(Settings settings)
        {
            string name = settings.Theme;
            if (name == "system") name = SystemUsesDark() ? "dark" : "light";
            var theme = name == "high-contrast" ? HighContrastTheme() : name == "dark" ? DarkTheme() : LightTheme();
            if (name == "custom") theme = CustomTheme(settings.CustomColors);

            if (!IsDefaultFont(settings.UiFont)) theme.UiFont = new FontFamily(settings.UiFont + ", Segoe UI");
            theme.UiSize = settings.UiFontSize;
            theme.UiUnit = WidthOf(theme.UiFont, theme.UiSize) / WidthOf(new FontFamily("Segoe UI"), 13);
            theme.CodeFace = CodeTypeface(settings.EditorFont);
            theme.CodeSize = settings.EditorFontSize;
            Current = theme;
            Changed?.Invoke();
        }

        static bool SystemUsesDark()
        {
            try { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int light && light == 0; }
            catch (Exception e) when (e is System.IO.IOException || e is System.Security.SecurityException) { return false; }
        }

        static Theme LightTheme() => new Theme
        {
            Background = Hex("eef0f5"), Surface = Hex("ffffff"), Header = Hex("f7f8fb"), Border = Hex("d9dde7"), Text = Hex("1f2533"), Dim = Hex("5f6980"),
            Accent = Hex("4f46e5"), Danger = Hex("cf2635"), Ok = Hex("0f7a52"), Warn = Hex("9a5b00"), Ours = Hex("1a66d1"), Theirs = Hex("b4540a"),
            Manual = Hex("7c3aed"), Removed = Hex("cf2635"), Editor = Hex("ffffff"),
            Keyword = Hex("2947b8"), String = Hex("8a3b12"), Comment = Hex("5d7a5f"), Number = Hex("0b6e6e"), Meta = Hex("7a3e9d"),
        };

        static Theme DarkTheme() => new Theme
        {
            Dark = true,
            Background = Hex("12141a"), Surface = Hex("1a1d25"), Header = Hex("20242e"), Border = Hex("323848"), Text = Hex("e3e6ed"), Dim = Hex("99a2b5"),
            Accent = Hex("8b8df8"), Danger = Hex("f4717d"), Ok = Hex("4cc38a"), Warn = Hex("e0a34a"), Ours = Hex("69a5fb"), Theirs = Hex("ee9c55"),
            Manual = Hex("b594f5"), Removed = Hex("f4717d"), Editor = Hex("1a1d25"),
            Keyword = Hex("8fb1ff"), String = Hex("e0a58a"), Comment = Hex("83a386"), Number = Hex("6fcfc8"), Meta = Hex("cba6f2"),
        };

        static Theme HighContrastTheme() => new Theme
        {
            Dark = true, HighContrast = true,
            Background = Colors.Black, Surface = Colors.Black, Header = Hex("101010"), Border = Hex("ffffff"), Text = Colors.White, Dim = Hex("dcdcdc"),
            Accent = Hex("ffe14d"), Danger = Hex("ff6b6b"), Ok = Hex("5dff9b"), Warn = Hex("ffd24d"), Ours = Hex("66b8ff"), Theirs = Hex("ffa64d"),
            Manual = Hex("d9a6ff"), Removed = Hex("ff6b6b"), Editor = Colors.Black,
            Keyword = Hex("8cc8ff"), String = Hex("ffc3a0"), Comment = Hex("a8e6a8"), Number = Hex("80fff2"), Meta = Hex("e5bfff"),
        };

        static Theme CustomTheme(Dictionary<string, string> colors)
        {
            Color Pick(string token, Color fallback) => colors.TryGetValue(token, out string hex) && TryHex(hex, out var color) ? color : fallback;
            var editor = Pick("editorBg", Hex("ffffff"));
            var theme = Luminance(editor) > 0.35 ? LightTheme() : DarkTheme();
            theme.Editor = editor;
            theme.Background = Pick("bg", theme.Background);
            theme.Surface = Pick("bgElevated", theme.Surface);
            theme.Header = Pick("bgPanelHeader", theme.Header);
            theme.Border = Pick("border", theme.Border);
            theme.Text = Pick("text", theme.Text);
            theme.Dim = Pick("textDim", theme.Dim);
            theme.Accent = Pick("accent", theme.Accent);
            theme.Ours = Pick("current", theme.Ours);
            theme.Theirs = Pick("incoming", theme.Theirs);
            theme.Danger = Pick("conflict", theme.Danger);
            theme.Ok = Pick("resolved", theme.Ok);
            theme.Warn = Pick("warn", theme.Warn);
            theme.Removed = Pick("diffRemoved", theme.Removed);
            return theme;
        }

        public Color Token(string token)
        {
            switch (token)
            {
                case "bg": return Background;
                case "bgElevated": return Surface;
                case "bgPanelHeader": return Header;
                case "border": return Border;
                case "text": return Text;
                case "textDim": return Dim;
                case "accent": return Accent;
                case "current": return Ours;
                case "incoming": return Theirs;
                case "conflict": return Danger;
                case "resolved": return Ok;
                case "warn": return Warn;
                case "diffRemoved": return Removed;
                default: return Editor;
            }
        }

        /// <summary>The editor lays text out on a grid, so only fixed-width fonts qualify.</summary>
        public static bool IsMonospaced(string family)
        {
            var face = new Typeface(family);
            if (!face.TryGetGlyphTypeface(out var glyphs)) return false;
            if (!glyphs.FamilyNames.Values.Any(n => string.Equals(n, family, StringComparison.OrdinalIgnoreCase)) &&
                !glyphs.Win32FamilyNames.Values.Any(n => string.Equals(n, family, StringComparison.OrdinalIgnoreCase))) return false;
            double? width = null;
            foreach (char ch in "iW0.m")
            {
                if (!glyphs.CharacterToGlyphMap.TryGetValue(ch, out ushort index)) return false;
                double advance = glyphs.AdvanceWidths[index];
                if (width.HasValue && Math.Abs(width.Value - advance) > 0.001) return false;
                width = advance;
            }
            return true;
        }

        static Typeface CodeTypeface(string wanted)
        {
            var family = IsDefaultFont(wanted) || !IsMonospaced(wanted.Trim()) ? DefaultFont : new FontFamily(wanted.Trim() + ", Consolas, Segoe UI");
            return new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        }
    }
}
