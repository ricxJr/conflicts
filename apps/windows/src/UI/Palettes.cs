using System.Linq;
using System.Windows.Media;

namespace Conflictz.UI
{
    /// <summary>The colors of one ready-made theme.</summary>
    public sealed class Palette
    {
        public readonly string Id;
        /// <summary>Proper name, the same in every language. Null for the app's own themes, whose names are in Strings.</summary>
        public readonly string Name;
        public readonly bool Dark;
        /// <summary>In the order explained in <see cref="Palettes"/>.</summary>
        public readonly Color[] Colors;

        public Palette(string id, string name, bool dark, string colors)
        {
            Id = id;
            Name = name;
            Dark = dark;
            Colors = colors.Split(' ').Where(c => c != "|").Select(Theme.Hex).ToArray();
        }

        public string Title => Name ?? Strings.T("theme." + Id);
    }

    /// <summary>
    /// Every ready-made theme. Each line has three groups:
    /// window, panels, panel titles, code, borders, text, secondary text, main button |
    /// conflict, resolved, warning, destination, source, edited by hand |
    /// keyword, string, comment, number, meta.
    /// They follow what the authors of each theme published, except where two of them would be
    /// taken for one another here. Those too faint for text are adjusted when the theme is built (see Theme.From).
    /// </summary>
    public static class Palettes
    {
        public static readonly Palette[] All =
        {
            new Palette("light", null, false, "eef0f5 ffffff f7f8fb ffffff d9dde7 1f2533 5f6980 4f46e5 | cf2635 0f7a52 9a5b00 1a66d1 b4540a 7c3aed | 2947b8 8a3b12 5d7a5f 0b6e6e 7a3e9d"),
            new Palette("dark", null, true, "131315 1a1a1d 242428 1e1e21 3a3a42 e6e6ea a3a3ae 7c7cff | ff6467 3ecf8e f5c04a 4ea1ff ff9f45 b78bff | 6cb6ff e0987a 74a865 b5cea8 d18fcb"),
            new Palette("high-contrast", null, true, "000000 000000 101010 000000 ffffff ffffff dcdcdc ffe14d | ff6b6b 5dff9b ffd24d 66b8ff ffa64d d9a6ff | 8cc8ff ffc3a0 a8e6a8 80fff2 e5bfff"),

            new Palette("dracula", "Dracula", true, "191a21 21222c 2f3142 282a36 44475a f8f8f2 a4abcb bd93f9 | ff5555 50fa7b f1fa8c 8be9fd ffb86c bd93f9 | ff79c6 f1fa8c 6272a4 bd93f9 50fa7b"),
            new Palette("one-dark", "One Dark", true, "181a1f 21252b 2c313a 282c34 3e4451 abb2bf 9da5b4 c678dd | e06c75 98c379 e5c07b 61afef d19a66 c678dd | c678dd 98c379 5c6370 d19a66 61afef"),
            new Palette("tokyo-night", "Tokyo Night", true, "101017 16161e 1f2133 1a1b26 30354f c0caf5 8f98c4 bb9af7 | f7768e 9ece6a e0af68 7aa2f7 ff9e64 bb9af7 | bb9af7 9ece6a 565f89 ff9e64 7dcfff"),
            new Palette("catppuccin-mocha", "Catppuccin Mocha", true, "11111b 181825 27273a 1e1e2e 45475a cdd6f4 a6adc8 cba6f7 | f38ba8 a6e3a1 f9e2af 89b4fa fab387 cba6f7 | cba6f7 a6e3a1 7f849c fab387 f5c2e7"),
            new Palette("github-dark", "GitHub Dark", true, "010409 0d1117 161b22 0d1117 30363d e6edf3 8d96a0 8957e5 | f85149 3fb950 d29922 58a6ff f0883e a371f7 | ff7b72 a5d6ff 8b949e 79c0ff d2a8ff"),
            new Palette("monokai", "Monokai", true, "171814 1e1f1c 32332b 272822 49483e f8f8f2 a8a794 ae81ff | f92672 a6e22e e6db74 66d9ef fd971f ae81ff | f92672 e6db74 88846f ae81ff a6e22e"),
            new Palette("nord", "Nord", true, "242933 2a2f3a 323846 2e3440 4c566a e5e9f0 a9b4c8 5e81ac | bf616a a3be8c d08770 88c0d0 ebcb8b b48ead | 81a1c1 a3be8c 616e88 b48ead 8fbcbb"),
            new Palette("gruvbox-dark", "Gruvbox Dark", true, "171819 1d2021 32302f 282828 504945 ebdbb2 a89984 fabd2f | fb4934 b8bb26 fabd2f 83a598 fe8019 d3869b | fb4934 b8bb26 928374 d3869b 8ec07c"),
            new Palette("night-owl", "Night Owl", true, "010b14 01111d 0b2942 011627 1d3b53 d6deeb 8badc1 7fdbca | ef5350 22da6e f78c6c 82aaff ffcb8b c792ea | c792ea ecc48d 637777 f78c6c 7fdbca"),
            new Palette("rose-pine", "Rosé Pine", true, "12101b 1f1d2e 26233a 191724 403d52 e0def4 908caa c4a7e7 | eb6f92 95b878 f6c177 9ccfd8 f6c177 c4a7e7 | 31748f f6c177 6e6a86 ebbcba c4a7e7"),
            new Palette("kanagawa", "Kanagawa", true, "121218 181820 2a2a37 1f1f28 3f3f54 dcd7ba a6a69c 957fb8 | ff5d62 98bb6c e6c384 7e9cd8 ffa066 d27e99 | 957fb8 98bb6c 727169 d27e99 7aa89f"),
            new Palette("everforest", "Everforest", true, "1e2326 272e33 343f44 2d353b 4f585e d3c6aa 9da9a0 a7c080 | f85552 a7c080 dbbc7f 7fbbb3 e69875 d699b6 | e67e80 83c092 859289 d699b6 dbbc7f"),
            new Palette("ayu-mirage", "Ayu Mirage", true, "171b24 1f2430 2b3142 242936 3a4154 cccac2 8a9199 ffcc66 | ff6666 87d96c ffd173 73d0ff ffad66 dfbfff | ffad66 d5ff80 6c7a8b dfbfff 95e6cb"),
            new Palette("palenight", "Palenight", true, "1b1e2b 232736 32374d 292d3e 434a67 bfc7d5 959dcb c792ea | ff5370 c3e88d f78c6c 82aaff ffcb6b c792ea | c792ea c3e88d 676e95 f78c6c 89ddff"),
            new Palette("synthwave", "SynthWave '84", true, "171320 241b2f 34294f 262335 4a3a6e f7f3ff b0abd3 ff7edb | fe4450 72f1b8 f97e72 36f9f6 fede5d c58fff | fede5d ff8b39 848bbd f97e72 36f9f6"),
            new Palette("solarized-dark", "Solarized Dark", true, "001b22 00252f 073642 002b36 1f4d59 93a1a1 839496 2aa198 | dc322f 859900 cb4b16 268bd2 b58900 6c71c4 | 859900 2aa198 586e75 d33682 cb4b16"),

            new Palette("github-light", "GitHub Light", false, "eaeef2 ffffff f6f8fa ffffff d0d7de 1f2328 59636e 8250df | cf222e 1a7f37 9a6700 0969da bc4c00 8250df | cf222e 0a3069 6e7781 0550ae 6639ba"),
            new Palette("one-light", "One Light", false, "e5e5e6 fafafa f0f0f1 fafafa d4d4d8 383a42 696c77 a626a4 | e45649 50a14f 986801 4078f2 c18401 a626a4 | a626a4 50a14f a0a1a7 986801 4078f2"),
            new Palette("catppuccin-latte", "Catppuccin Latte", false, "dce0e8 eff1f5 e6e9ef eff1f5 bcc0cc 4c4f69 6c6f85 8839ef | d20f39 40a02b df8e1d 1e66f5 fe640b 8839ef | 8839ef 40a02b 8c8fa1 fe640b 179299"),
            new Palette("rose-pine-dawn", "Rosé Pine Dawn", false, "f2e9e1 fffaf3 f7efe7 faf4ed dfdad9 464261 797593 907aa9 | b4637a 5f8a4e ea9d34 286983 ea9d34 907aa9 | 286983 ea9d34 9893a5 d7827e 907aa9"),
            new Palette("gruvbox-light", "Gruvbox Light", false, "ebdbb2 fbf1c7 f2e5bc fbf1c7 d5c4a1 3c3836 665c54 427b58 | 9d0006 79740e b57614 076678 d6680e 8f3f71 | 9d0006 79740e 7c6f64 8f3f71 427b58"),
            new Palette("solarized-light", "Solarized Light", false, "eee8d5 fdf6e3 f5eedb fdf6e3 d9d2bd 586e75 657b83 2aa198 | dc322f 859900 cb4b16 268bd2 bf8000 6c71c4 | 859900 2aa198 93a1a1 d33682 cb4b16"),
        };

        public static Palette Find(string id) => All.FirstOrDefault(p => p.Id == id);
    }
}
