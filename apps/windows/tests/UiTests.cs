using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Conflictz.Engine;
using Conflictz.IO;
using Conflictz.UI;

namespace Conflictz.Tests
{
    static class UiTests
    {
        [Test] static void OpensOnTheFirstConflict()
        {
            using (var ui = new UiHarness())
            {
                Check.Equal(1, ui.W.ActiveConflictNumber);
                Check.Equal(2, ui.W.Document.UnresolvedCount);
                Check.True(ui.Button("use-left") != null && ui.Button("use-both") != null && ui.Button("use-hand") != null, "card offers every answer");
                ui.Snapshot("columns");
            }
        }

        [Test] static void BenchCanBeWiderThanTheScreen()
        {
            using (var ui = new UiHarness(width: SystemParameters.PrimaryScreenWidth + 700)) Check.True(ui.Window.ActualWidth > SystemParameters.PrimaryScreenWidth + 600, "tests must not depend on the monitor");
        }

        [Test] static void ResolvesWithButtonsAndSaves()
        {
            using (var ui = new UiHarness())
            {
                ui.Click("use-suggestion");
                ui.Click("next");
                ui.Click("use-right");
                Check.Equal(0, ui.W.Document.UnresolvedCount);
                ui.Snapshot("resolved");
                ui.Click("save-close");
                Check.True(!ui.Window.IsVisible, "closed");
                Check.Equal(0, ui.Window.ExitCode);
                string saved = File.ReadAllText(ui.ResultPath);
                Check.True(saved.Contains("const requestTimeout = 5000;") && saved.Contains("log(order.user)") && saved.Contains("discount") && saved.Contains("credit") && !saved.Contains("<<<<"), saved);
            }
        }

        [Test] static void SidesCanBeSwappedAndKeysFollowTheScreen()
        {
            using (var ui = new UiHarness())
            {
                Check.Equal("Current Result Incoming", string.Join(" ", ui.Panes.Select(p => p.Role)));
                ui.Click("swap");
                Check.Equal("Incoming Result Current", string.Join(" ", ui.Panes.Select(p => p.Role)));
                ui.Key(Key.Left, ModifierKeys.Alt);
                Check.Equal(Choice.Incoming, ui.W.Document.Segments.First(s => s.IsConflict).Choice, "left is now the source");
                ui.Key(Key.D1, ModifierKeys.Alt);
                Check.Equal(Choice.Current, ui.W.Document.Segments.First(s => s.IsConflict).Choice, "Alt+1 is always the destination");
                ui.Snapshot("swapped");
            }
        }

        static IEnumerable<string[]> Permutations(string[] items)
        {
            if (items.Length <= 1) { yield return items; yield break; }
            foreach (string first in items)
                foreach (var rest in Permutations(items.Where(i => i != first).ToArray())) yield return new[] { first }.Concat(rest).ToArray();
        }

        [Test] static void EveryPanelOrderShowsAsAskedAndStaysAligned()
        {
            using (var ui = new UiHarness())
                foreach (var order in Permutations(Settings.Panels))
                    foreach (string place in new[] { "columns", "bottom", "top" })
                    {
                        ui.Settings.PanelOrder = order;
                        ui.Settings.ResultPosition = place;
                        ui.Settings.ShowBase = true;
                        ui.Settings.ShowRemoved = order[0] == "base";
                        UiHarness.Pump();
                        var expected = order.Where(r => place == "columns" || r != "result");
                        var inline = ui.Panes.Where(p => place == "columns" || p.Role != Role.Result);
                        Check.Lines(expected, inline.Select(p => p.Role.ToString().ToLowerInvariant()), place);
                        Aligned(ui);
                    }
        }

        /// <summary>The promise of the whole screen: a line all versions share is at one height everywhere.</summary>
        static void Aligned(UiHarness ui)
        {
            var map = ui.W.Main.Map;
            var document = ui.W.Document;
            for (int i = 0; i < document.Segments.Length; i++)
            {
                var s = document.Segments[i];
                if (s.Kind != SegmentKind.Stable) continue;
                for (int k = 0; k < s.BaseCount; k++)
                {
                    int row = map.RowOf(Role.Base, s.BaseStart + k);
                    Check.Equal(row, map.RowOf(Role.Current, s.CurrentStart + k), "current row");
                    Check.Equal(row, map.RowOf(Role.Incoming, s.IncomingStart + k), "incoming row");
                    if (ui.W.Docked == null) Check.Equal(row, map.RowOf(Role.Result, document.ResultStart(i) + k), "result row");
                }
            }
        }

        [Test] static void RowsAndLinesAreInverses()
        {
            var r = new Random(9);
            for (int n = 0; n < 300; n++)
            {
                var o = Enumerable.Range(0, r.Next(40)).Select(_ => "l" + r.Next(9)).ToArray();
                var d = new MergeDocument(Merger.Analyze(string.Join("\n", o), string.Join("\n", EngineTests.Mutate(r, o, r.Next(5), 5)), string.Join("\n", EngineTests.Mutate(r, o, r.Next(5), 5))));
                foreach (var s in d.Segments.Where(s => s.IsConflict && r.Next(2) == 0).ToList()) d.Resolve(s.Id, Choice.IncomingCurrent);
                foreach (bool removed in new[] { false, true })
                    foreach (bool only in new[] { false, true })
                    {
                        var roles = new[] { Role.Current, Role.Base, Role.Result, Role.Incoming };
                        var map = new RowMap(d, roles, removed, only, s => false, s => 5);
                        foreach (var role in roles)
                        {
                            var seen = new List<int>();
                            for (int row = 0; row < map.Rows; row++)
                            {
                                var info = map.At(role, row);
                                if (info.Kind != RowKind.Line) continue;
                                seen.Add(info.Line);
                                Check.Equal(row, map.RowOf(role, info.Line), $"run {n} {role}");
                            }
                            int count = role == Role.Current ? d.Input.Current.Length : role == Role.Incoming ? d.Input.Incoming.Length : role == Role.Base ? d.Input.Base.Length : d.Lines.Count;
                            if (!only) Check.Lines(Enumerable.Range(0, count).Select(x => x.ToString()), seen.Select(x => x.ToString()), $"run {n} {role} shows every line once");
                        }
                    }
            }
        }

        [Test] static void JetBrainsMonoIsTheDefaultEverywhere()
        {
            using (var ui = new UiHarness())
            {
                foreach (var weight in new[] { FontWeights.Normal, FontWeights.SemiBold })
                {
                    var face = new System.Windows.Media.Typeface(Theme.Current.UiFont, FontStyles.Normal, weight, FontStretches.Normal);
                    Check.True(face.TryGetGlyphTypeface(out var glyphs) && glyphs.FontUri.Scheme == "pack" && glyphs.FamilyNames.Values.Any(n => n.StartsWith("JetBrains Mono NL")), "interface uses the font inside the program");
                    Check.Equal(weight, glyphs.Weight, "real weight, not simulated");
                }
                Check.True(Theme.Current.CodeFace.TryGetGlyphTypeface(out var code) && code.FontUri.Scheme == "pack", "code too");
                ui.Settings.EditorFont = "Arial";
                Check.True(Theme.Current.CodeFace.TryGetGlyphTypeface(out code) && code.FontUri.Scheme == "pack", "a proportional font is refused for code");
                ui.Settings.EditorFont = "Consolas";
                Check.True(Theme.Current.CodeFace.TryGetGlyphTypeface(out code) && code.FontUri.Scheme == "file", "other choices still work");
            }
        }

        [Test] static void BarsFitAtEveryWidth()
        {
            var bars = new[] { new[] { "prev", "counter", "next", "solve-easy", "swap", "layout-columns", "layout-bottom", "view", "settings" }, new[] { "encoding", "eol", "cancel", "save", "save-close" } };
            foreach (var setup in new Action<Settings>[] { s => { }, s => { s.Language = "en"; s.UiFont = "Segoe UI"; }, s => s.UiFontSize = 16 })
                using (var ui = new UiHarness(setup: setup))
                    foreach (int width in new[] { 900, 960, 1024, 1100, 1200, 1300, 1450, 1700, 2600 })
                    {
                        if (ui.Settings.UiFontSize > 13 && width < 1100) continue;
                        ui.Window.Width = width;
                        UiHarness.Pump();
                        double inside = ((FrameworkElement)ui.Window.Content).ActualWidth;
                        foreach (var bar in bars)
                        {
                            double end = 0;
                            foreach (string id in bar)
                            {
                                var button = ui.Button(id);
                                string context = $"{id} at {width} ({ui.Settings.UiFont} {ui.Settings.UiFontSize})";
                                Check.True(button != null, context + " is missing");
                                double x = ui.X(button);
                                Check.True(button.ActualWidth >= button.NaturalWidth - 1, context + $" is cut: {button.ActualWidth} of {button.NaturalWidth}");
                                Check.True(x >= end - 0.5 && x + button.ActualWidth <= inside + 0.5, context + $" overlaps: {x} after {end}, window {inside}");
                                end = x + button.ActualWidth;
                            }
                        }
                        foreach (string id in new[] { "use-both", "use-hand", "use-suggestion" })
                            if (ui.Settings.UiFontSize == 13) Check.True(ui.Button(id).ActualWidth >= ui.Button(id).NaturalWidth - 1, $"{id} is cut at {width} ({ui.Settings.UiFont}): {ui.Button(id).Text} {ui.Button(id).ActualWidth:0.0} of {ui.Button(id).NaturalWidth:0.0}, card {((FrameworkElement)System.Windows.Media.VisualTreeHelper.GetParent(ui.Button(id))).ActualWidth:0}");
                    }
        }

        static readonly string[] Themes = Palettes.All.Select(p => p.Id).Concat(new[] { "custom", "system" }).ToArray();

        [Test] static void LooksRightInEveryTheme()
        {
            using (var ui = new UiHarness(setup: s => s.ResultPosition = "bottom"))
                foreach (string theme in Themes)
                {
                    ui.Settings.Theme = theme;
                    UiHarness.Pump();
                    ui.Snapshot("theme-" + theme);
                }
        }

        [Test] static void EveryThemeIsReadable()
        {
            foreach (string id in Themes)
            {
                var t = Theme.Create(id, Settings.InMemory());
                void Reads(string what, System.Windows.Media.Color ink, System.Windows.Media.Color on, double least) =>
                    Check.True(Theme.Contrast(ink, on) >= least, $"{id}: {what} has contrast {Theme.Contrast(ink, on):0.0}, {Theme.ToHex(ink)} on {Theme.ToHex(on)}");
                foreach (var on in new[] { t.Editor, t.Surface, t.Header })
                {
                    Reads("text", t.Text, on, 7);
                    Reads("secondary text", t.Dim, on, 4.5);
                    foreach (var ink in new[] { t.Danger, t.Ok, t.Warn, t.Ours, t.Theirs, t.Manual }) Reads("a label", ink, on, on == t.Header ? 3.5 : 4.5);
                }
                foreach (var side in new[] { t.Ours, t.Theirs })
                {
                    Reads("a highlighted word", t.Text, t.Tint(side, 0.3), 4.5);
                    foreach (var ink in new[] { t.Keyword, t.String, t.Comment, t.Number, t.Meta }) { Reads("code", ink, t.Editor, 4.5); Reads("code in a change", ink, t.Tint(side, 0.11), 3.5); }
                }
                foreach (var fill in new[] { t.Accent, t.Ours, t.Theirs, t.Danger }) Reads("a filled button", Theme.On(fill), fill, 4);
                Reads("the main button", t.Accent, t.Surface, 2.5);
            }
        }

        /// <summary>How different two colors look (CIE76); around 2 is the least anyone notices.</summary>
        static double Difference(System.Windows.Media.Color a, System.Windows.Media.Color b)
        {
            double[] Lab(System.Windows.Media.Color c)
            {
                double Linear(byte v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
                double Curve(double v) => v > 0.008856 ? Math.Pow(v, 1 / 3.0) : 7.787 * v + 16 / 116.0;
                double r = Linear(c.R), g = Linear(c.G), l = Linear(c.B);
                double x = Curve((0.4124 * r + 0.3576 * g + 0.1805 * l) / 0.9505), y = Curve(0.2126 * r + 0.7152 * g + 0.0722 * l), z = Curve((0.0193 * r + 0.1192 * g + 0.9505 * l) / 1.089);
                return new[] { 116 * y - 16, 500 * (x - y), 200 * (y - z) };
            }
            return Math.Sqrt(Lab(a).Zip(Lab(b), (x, y) => (x - y) * (x - y)).Sum());
        }

        /// <summary>The colors say where each line comes from, so no theme may bring two of them close.</summary>
        [Test] static void SidesNeverLookAlikeInAnyTheme()
        {
            foreach (string id in Themes)
            {
                var t = Theme.Create(id, Settings.InMemory());
                foreach (var (name, a, b, least) in new[] { ("destination and source", t.Ours, t.Theirs, 40.0), ("source and conflict", t.Theirs, t.Danger, 25), ("destination and conflict", t.Ours, t.Danger, 40), ("destination and resolved", t.Ours, t.Ok, 25), ("source and resolved", t.Theirs, t.Ok, 25), ("conflict and resolved", t.Danger, t.Ok, 40), ("destination and edited", t.Ours, t.Manual, 20), ("source and edited", t.Theirs, t.Manual, 25) })
                    Check.True(Difference(a, b) >= least, $"{id}: {name} are too close, {Difference(a, b):0} ({Theme.ToHex(a)} and {Theme.ToHex(b)})");
            }
        }

        [Test] static void ThemesArePickedFromTheirPreviews()
        {
            using (var ui = new UiHarness(setup: s => s.Theme = "from-a-newer-version"))
            {
                Check.Equal("system", Theme.IdOf(ui.Settings), "an unknown theme is not an error");
                ui.Window.ShowSettings("look");
                UiHarness.Pump();
                string Chosen() => string.Join(",", UiHarness.All<ThemeCard>(ui.Window).Where(card => card.Active).Select(card => card.Id));
                Check.Lines(Themes.OrderBy(id => id, StringComparer.Ordinal), UiHarness.All<ThemeCard>(ui.Window).Select(card => card.Id).OrderBy(id => id, StringComparer.Ordinal), "one preview each");
                Check.Equal("system", Chosen());
                ui.Click("theme-dracula");
                Check.Equal("dracula", ui.Settings.Theme);
                Check.Equal("dracula", Chosen(), "only the one clicked");
                Check.Equal("#282a36", Theme.ToHex(Theme.Current.Editor), "applied at once");
                Check.True(ui.Button("color-bg") == null && UiHarness.All<System.Windows.Controls.TextBox>(ui.Window).Count() == 0, "nothing to fill in");

                var scroll = UiHarness.All<System.Windows.Controls.ScrollViewer>(ui.Window).Single();
                scroll.ScrollToVerticalOffset(60);
                UiHarness.Pump();
                ui.Click("theme-custom");
                Check.Equal("custom", Chosen());
                Check.Equal(Theme.CustomTokens.Length, UiHarness.All<System.Windows.Controls.TextBox>(ui.Window).Count(), "the custom theme brings its colors");
                Check.Equal(60.0, scroll.VerticalOffset, "and the page stays where it was");
                ui.Click("theme-nord");
                Check.Equal("nord", Chosen());
                Check.Equal(0, UiHarness.All<System.Windows.Controls.TextBox>(ui.Window).Count(), "which leave with it");
                scroll.ScrollToEnd();
                ui.Snapshot("settings-themes-end");
            }
        }

        [Test] static void OpensWithTheResultBelowAndSpacesVisible()
        {
            using (var ui = new UiHarness(setup: s => s.ResultPosition = Settings.InMemory().ResultPosition))
            {
                Check.True(ui.W.Docked != null && ui.Button("layout-bottom").Active, "result below");
                Check.True(ui.Y(ui.Pane(Role.Result)) > ui.Y(ui.Pane(Role.Current)) + 100, "really below");
                Check.True(ui.W.Painter.ShowWhitespace, "spaces and tabs");
                ui.Snapshot("defaults");
            }
        }

        /// <summary>Under a side's lines there is only the room the other side leaves, sometimes a single row.</summary>
        [Test] static void ButtonAndAuthorStayInsideTheirConflict()
        {
            // Conflict number n has one line here and n on the other side.
            string Text(Func<int, string> lines) => string.Concat(Enumerable.Range(1, 6).Select(n => $"antes {n}\n{lines(n)}\ndepois {n}\n"));
            LineCommit By(string who) => new LineCommit { Sha = "0123456789abcdef", Author = who, Mail = "a@b", Committer = who, Summary = "#123 ajusta o cálculo", When = DateTime.Today.AddDays(-5) };
            using (var ui = new UiHarness(Text(n => "x"), Text(n => "minha linha"), Text(n => string.Join("\n", Enumerable.Range(0, n).Select(i => "outra linha " + i))), "autor.txt", s => s.ResultPosition = "bottom"))
            {
                ui.W.SetAuthors(Side.Current, Enumerable.Repeat(By("Ana"), 99).ToArray(), null);
                ui.W.SetAuthors(Side.Incoming, Enumerable.Repeat(By("Bruno"), 99).ToArray(), null);
                foreach (int size in new[] { 10, 20, 13 })
                {
                    ui.Settings.EditorFontSize = size;
                    foreach (var conflict in ui.W.Document.Segments.Where(s => s.IsConflict))
                    {
                        ui.W.Activate(conflict.Id, true);
                        UiHarness.Pump();
                        var map = ui.W.Main.Map;
                        int index = ui.W.Document.IndexOf(conflict.Id), first = map.FirstRow(index);
                        foreach (var role in new[] { Role.Current, Role.Incoming })
                        {
                            string context = $"{role}, {conflict.IncomingCount} line(s) on the other side, size {size}";
                            double height = ui.W.Painter.RowHeight, own = (first + map.OwnRows(role, index)) * height - ui.W.Main.ScrollY, end = (first + map.RowCount(index)) * height - ui.W.Main.ScrollY;
                            Rect pill = ui.Pane(role).PillArea(conflict, index, out _), author = ui.Pane(role).AuthorArea(conflict, index);
                            Check.True(!author.IsEmpty && author.Top >= own - 1 && author.Bottom <= end + 1, $"{context}: author at {author.Top:0}..{author.Bottom:0}, room {own:0}..{end:0}");
                            Check.True(pill.Top >= own && pill.Bottom <= end, $"{context}: button at {pill.Top:0}..{pill.Bottom:0}, room {own:0}..{end:0}");
                            Check.True(author.Left >= pill.Right || author.Top >= pill.Bottom - 1, $"{context}: author over the button");
                        }
                    }
                }
                ui.W.Activate(ui.W.Document.Segments.First(s => s.IsConflict).Id, true);
                ui.Snapshot("author-room");
            }
        }

        [Test] static void TypingInTheResultWorksLikeAnEditor()
        {
            using (var ui = new UiHarness())
            {
                var pane = ui.Pane(Role.Result);
                pane.Select(new TextPos(0, 8), new TextPos(0, 8));
                foreach (char ch in "bcç") pane.Insert(ch.ToString(), true);
                Check.Equal("import abcç", ui.W.Document.Lines[0]);
                ui.Key(Key.Enter);
                ui.Key(Key.Tab);
                Check.Equal("", ui.W.Document.Lines[1].Trim());
                ui.Key(Key.Z, ModifierKeys.Control); ui.Key(Key.Z, ModifierKeys.Control); ui.Key(Key.Z, ModifierKeys.Control);
                Check.Equal("import a", ui.W.Document.Lines[0]);
                Check.True(!ui.W.Document.CanUndo, "typed letters undo together");
                pane.Select(new TextPos(2, 4), new TextPos(2, 4));
                ui.Key(Key.Enter);
                Check.Equal("func", ui.W.Document.Lines[2]);
                ui.Key(Key.Back);
                Check.Equal("function total(order) {", ui.W.Document.Lines[2]);
            }
        }

        [Test] static void ClickingTheGutterTakesAndReturnsAChange()
        {
            using (var ui = new UiHarness())
            {
                var pane = ui.Pane(Role.Current);
                int index = Array.FindIndex(ui.W.Document.Segments, s => s.Change == ChangeKind.CurrentOnly && s.Kind == SegmentKind.Change);
                var box = new Point(pane.ActualWidth, 0);
                double y = (ui.W.Main.Map.FirstRow(index) + 0.5) * ui.W.Painter.RowHeight - ui.W.Main.ScrollY;
                for (double x = 0; x < 80; x += 4)
                {
                    pane.Press(new Point(x, y), 1, ModifierKeys.None);
                    pane.Release();
                    if (ui.W.Document.Segments[index].Choice == Choice.Base) { box = new Point(x, y); break; }
                }
                Check.True(box.X < 80, "the gutter answers to clicks");
                Check.True(!ui.W.Document.Lines.Contains("  discount(order);"), "taken out");
                pane.Press(box, 1, ModifierKeys.None);
                Check.True(ui.W.Document.Lines.Contains("  discount(order);"), "back in");
            }
        }

        [Test] static void LeftoverMarkersAreNotAResolution()
        {
            using (var ui = new UiHarness())
            {
                ui.Click("use-left"); ui.Click("next"); ui.Click("use-left");
                ui.W.Document.Replace(new TextPos(1, 0), new TextPos(1, 0), "<<<<<<< HEAD");
                ui.Click("save");
                Check.True(ui.Window.HasOverlay, "warns");
                ui.Click("dialog-save-anyway");
                Check.Equal(1, ui.Window.ExitCode, "git must keep it as conflicted");
            }
        }

        [Test] static void KeysOnlyActWhereTheyShould()
        {
            using (var ui = new UiHarness())
            {
                Check.True(!ui.Window.Shortcut(Key.NumPad1, ModifierKeys.Alt), "Alt+1 on the pad types characters");
                ui.Settings.SetKeyBinding("swap-sides", "F8");
                ui.Key(Key.F8);
                Check.Equal(Role.Incoming, ui.Panes.First().Role, "F8 follows the person's choice");
                var before = ui.W.Document.Lines.Count;
                var typed = new TextCompositionEventArgs(Keyboard.PrimaryDevice, new TextComposition(InputManager.Current, ui.Button("use-both"), "z")) { RoutedEvent = UIElement.TextInputEvent };
                ui.Button("use-both").RaiseEvent(typed);
                Check.True(!ui.W.Document.CanUndo, "typing on a button changes nothing");
                var pane = ui.Pane(Role.Result);
                pane.Select(new TextPos(0, 7), new TextPos(0, 8));
                pane.Insert("a", true); pane.Insert("b", true);
                Check.Equal("import ab", ui.W.Document.Lines[0], "typing over the same letter");
            }
        }

        [Test] static void FoldsOpenForSearchAndStayOpenWhileTyping()
        {
            var o = Enumerable.Range(0, 80).Select(i => "line " + i).ToArray();
            var c = (string[])o.Clone(); c[0] = "x";
            var n = (string[])o.Clone(); n[0] = "y";
            using (var ui = new UiHarness(string.Join("\n", o), string.Join("\n", c), string.Join("\n", n), "fold.txt", s => s.OnlyChanges = true))
            {
                ui.Pane(Role.Current).Select(new TextPos(40, 0), new TextPos(40, 4));
                UiHarness.Pump();
                Check.Equal(-1, ui.W.Main.Map.FoldHiding(Role.Current, 40), "a match is never hidden");
                ui.Pane(Role.Result).Select(new TextPos(30, 0), new TextPos(30, 0));
                ui.Pane(Role.Result).Insert("z", true);
                UiHarness.Pump();
                Check.Equal(-1, ui.W.Main.Map.FoldHiding(Role.Result, 50), "typing does not fold what was open");
            }
        }

        [Test] static void ScrollsSidewaysToTheDifference()
        {
            string start = "\t\tset total = " + string.Join(" + ", Enumerable.Range(0, 30).Select(i => "valor" + i));
            using (var ui = new UiHarness(start + "\nx\ny\nz\na\n", start + " ; atual\nx\ny\nz\nb\n", start + " ; recebido\nx\ny\nz\nc\n", "long.mac"))
            {
                double left = ui.W.ScrollX, change = ui.W.Painter.X(start, start.Length);
                Check.True(left < change && change < left + ui.W.TextRoom, $"the change at {change:0} is inside {left:0}..{left + ui.W.TextRoom:0}");
                ui.Snapshot("long-lines");
                ui.Click("next");
                Check.Equal(0.0, ui.W.ScrollX, "and back for a short one");
            }
        }

        [Test] static void ResettingTheListWidthWorksEveryTime()
        {
            using (var ui = new UiHarness())
            {
                var split = UiHarness.All<SplitPanel>(ui.Window).First();
                for (int i = 0; i < 3; i++)
                {
                    split.Reset();
                    UiHarness.Pump();
                    double width = UiHarness.All<ChangeList>(ui.Window).Single().ActualWidth;
                    Check.True(width > 200 && width < 260, $"reset {i}: {width}");
                }
            }
        }

        [Test] static void AsksWhetherADeletedFileStays()
        {
            string root = Path.Combine(Path.GetTempPath(), "conflictz-del-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            void Do(params string[] args) => Git.RunBytes(root, out _, new[] { "-c", "user.name=t", "-c", "user.email=t" }.Concat(args).ToArray());
            string file = Path.Combine(root, "f.txt");
            Do("init", "-q", "-b", "main"); File.WriteAllText(file, "a\n"); Do("add", "."); Do("commit", "-qm", "a");
            Do("checkout", "-qb", "side"); File.WriteAllText(file, "b\n"); Do("commit", "-qam", "b");
            Do("checkout", "-q", "main"); Do("rm", "-q", "f.txt"); Do("commit", "-qm", "gone"); Do("merge", "side");
            using (var ui = new UiHarness())
            {
                ui.Window.OpenRepository(root);
                UiHarness.Pump();
                ui.Click("file:f.txt");
                ui.Snapshot("deleted-file");
                ui.Click("remove-file");
                Check.True(!File.Exists(file) && Git.ConflictedFiles(root).Count == 0, "deleted and settled in git");
                Check.True(ui.Button("open-file") != null && ui.Window.IsVisible, "back on the start page");
            }
            foreach (string path in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(root, true);
        }

        [Test] static void OffersToContinueAHalfEditedFile()
        {
            string b = "a\nx\nb\n", c = "a\nx1\nb\n", i = "a\nx2\nb\n";
            using (var ui = new UiHarness(b, c, i, "half.txt", disk: "a\n<<<<<<< main\nx1\n=======\nx2\nmine\nb\n"))
            {
                Check.True(ui.Window.HasOverlay, "asks on opening");
                ui.Snapshot("half-edited");
                ui.Click("dialog-continue-broken");
                Check.True(ui.W.Document.Lines.Contains("mine"), "the edited text is there");
                ui.Click("save");
                Check.True(ui.Window.HasOverlay, "and the leftover marker is not a resolution");
            }
        }

        [Test] static void CancelGoesBackToTheStartPage()
        {
            using (var ui = new UiHarness())
            {
                string path = Path.Combine(ui.Folder, "marks.txt");
                File.WriteAllText(path, "a\n<<<<<<< x\nb\n=======\nc\n>>>>>>> y\n");
                ui.Window.OpenFile(path);
                UiHarness.Pump();
                var closed = ui.Pane(Role.Result);
                ui.Click("cancel");
                Check.True(ui.Window.IsVisible && ui.Button("open-file") != null, "the window stays");
                closed.Select(new TextPos(0, 1), new TextPos(0, 1)); // the focus may come back to it while the start page loads
                ui.Window.OpenFile(path);
                UiHarness.Pump();
                ui.Click("use-left");
                ui.Click("cancel");
                ui.Click("dialog-discard");
                Check.True(ui.Window.IsVisible && ui.Button("open-file") != null, "asks, then goes back");
            }
        }

        [Test] static void BackupKeepsTheFileAsItWasFound()
        {
            using (var ui = new UiHarness(setup: s => s.Backup = true))
            {
                string original = File.ReadAllText(ui.ResultPath);
                ui.Click("use-left"); ui.Click("next"); ui.Click("use-left"); ui.Click("save");
                ui.W.Document.Replace(new TextPos(0, 0), new TextPos(0, 0), "z");
                ui.Click("save");
                Check.Equal(original, File.ReadAllText(ui.ResultPath + ".conflictz-backup"));
            }
        }

        [Test] static void UndoWorksFromAnyPanel()
        {
            using (var ui = new UiHarness())
            {
                ui.Click("use-left");
                ui.Pane(Role.Incoming).Focus();
                Check.True(ui.Window.Shortcut(Key.Z, ModifierKeys.Control), "handled by the window");
                Check.Equal(2, ui.W.Document.UnresolvedCount);
                Check.True(ui.Window.Shortcut(Key.Y, ModifierKeys.Control), "redo too");
                Check.Equal(1, ui.W.Document.UnresolvedCount);
            }
        }

        [Test] static void StartPageListsTheConflictsOfARepository()
        {
            using (var ui = new UiHarness())
            {
                ui.Window.OpenRepository(Path.GetTempPath());
                UiHarness.Pump();
                ui.Snapshot("home");
                Check.True(ui.Button("open-file") != null && ui.Button("setup-git") != null && ui.Button("star") != null, "start page");
            }
        }

        [Test] static void SavingWithConflictsAsksAndTellsGit()
        {
            using (var ui = new UiHarness())
            {
                ui.Click("use-left");
                ui.Click("save");
                Check.True(ui.Window.HasOverlay, "asks first");
                ui.Snapshot("dialog-unresolved");
                ui.Click("dialog-save-anyway");
                Check.Equal(1, ui.Window.ExitCode);
                Check.True(File.ReadAllText(ui.ResultPath).Contains("<<<<<<< main\n  log(order.id);\n=======\n  log(order.user);\n>>>>>>> feature/credit"), "markers for the open one");
                Check.True(!ui.W.Document.Dirty, "saved");
                ui.Click("cancel");
                Check.True(!ui.Window.IsVisible, "nothing to lose, closes at once");
            }
        }

        [Test] static void ContinuesFromAPartlyResolvedFile()
        {
            using (var ui = new UiHarness())
            {
                ui.Click("use-both");
                ui.W.Document.Replace(new TextPos(0, 0), new TextPos(0, 6), "require");
                ui.Click("save");
                ui.Click("dialog-save-anyway");
                var again = Session.Open(ui.Window.Session.Cli);
                var document = new MergeDocument(again.Input);
                Check.Equal(1, document.UnresolvedCount, "only what was open stays open");
                Check.Equal("require a", document.Lines[0], "typed text survives");
                Check.True(document.Lines.Contains("const timeout = 5000;") && document.Lines.Contains("const requestTimeout = 3000;"), "the decision survives");
            }
        }

        [Test] static void KeepsLatinTextIntactFromOpenToSave()
        {
            var latin = Encoding.GetEncoding(1252);
            string b = "\t; observação\r\n\tset x = 1\r\n\tquit\r\n", c = b.Replace("x = 1", "x = 2"), i = b.Replace("x = 1", "x = 3");
            using (var ui = new UiHarness(b, c, i, "sample.mac", null, latin))
            {
                ui.Click("use-right");
                ui.Click("save-close");
                Check.Equal(BitConverter.ToString(latin.GetBytes(i)), BitConverter.ToString(File.ReadAllBytes(Path.Combine(ui.Folder, "sample.mac"))));
            }
        }

        [Test] static void KeepsTheLineEndsTheWorkingFileHas()
        {
            using (var ui = new UiHarness("a\r\nx\r\n", "a\r\ny\r\n", "a\r\nz\r\n", "eol.txt"))
            {
                string path = Path.Combine(ui.Folder, "eol.txt");
                File.WriteAllText(path, "a\n<<<<<<< main\ny\n=======\nz\n>>>>>>> feature\n");
                Check.Equal(Eol.Lf, Session.Open(ui.Window.Session.Cli).Format.Eol, "disk wins over autocrlf copies");
            }
        }

        [Test] static void WarnsBeforeLosingCharactersOrForeignChanges()
        {
            var latin = Encoding.GetEncoding(1252);
            using (var ui = new UiHarness("ç\nx\n", "ç\na\n", "ç\nb\n", "a.txt", null, latin))
            {
                ui.Click("use-left");
                ui.W.Document.Replace(new TextPos(0, 0), new TextPos(0, 0), "→");
                ui.Click("save");
                Check.True(ui.Button("dialog-utf8") != null, "offers UTF-8");
                ui.Click("dialog-utf8");
                Check.Equal("→ç\na\n", File.ReadAllText(Path.Combine(ui.Folder, "a.txt")));
                File.WriteAllText(Path.Combine(ui.Folder, "a.txt"), "outro programa");
                ui.Click("save");
                Check.Equal("outro programa", File.ReadAllText(Path.Combine(ui.Folder, "a.txt")), "not overwritten yet");
                ui.Click("dialog-overwrite");
                Check.Equal("→ç\na\n", File.ReadAllText(Path.Combine(ui.Folder, "a.txt")));
            }
        }

        [Test] static void ClosingWithWorkInProgressAsks()
        {
            using (var ui = new UiHarness())
            {
                ui.Click("use-left");
                ui.Window.Close();
                Check.True(ui.Window.IsVisible && ui.Window.HasOverlay, "still open, asking");
                ui.Click("dialog-keep");
                Check.True(!ui.Window.HasOverlay && ui.Window.IsVisible, "keeps editing");
                ui.Key(Key.Escape);
                Check.True(ui.Window.IsVisible, "Esc never closes the app");
                ui.Window.Close();
                ui.Click("dialog-discard");
                Check.True(!ui.Window.IsVisible, "closed");
                Check.Equal(1, ui.Window.ExitCode);
            }
        }

        [Test] static void SettingsOpenInEveryLanguageAndSection()
        {
            using (var ui = new UiHarness())
                foreach (string language in new[] { "en", "pt-br" })
                {
                    ui.Settings.Language = language;
                    UiHarness.Pump();
                    foreach (string section in new[] { "look", "editor", "behavior", "keys" })
                    {
                        ui.Window.ShowSettings(section);
                        UiHarness.Pump();
                        ui.Snapshot("settings-" + section + "-" + language);
                    }
                    ui.Window.CloseOverlay();
                    Check.Equal(2, ui.W.Document.UnresolvedCount, "changing the language keeps the merge");
                }
        }

        [Test] static void ViewMenuArrangesThePanels()
        {
            using (var ui = new UiHarness())
            {
                ui.Click("view");
                FlatButton Item(string id) => UiHarness.All<FlatButton>(Ui.MenuContent).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id);
                UiHarness.Click(Item("right-current"));
                Check.Equal("Result Current Incoming", string.Join(" ", ui.Panes.Select(p => p.Role)));
                UiHarness.Click(Item("check-base"));
                Check.True(ui.Panes.Any(p => p.Role == Role.Base), "base panel");
                UiHarness.Click(Item("result-top"));
                Check.True(ui.W.Docked != null, "result above");
                ui.Snapshot("view-behind");
                ui.SnapshotMenu("view-menu");
                Ui.CloseMenu();
            }
        }

        [Test] static void EveryTextExistsInBothLanguages()
        {
            foreach (var entry in Strings.Table)
                Check.True(entry.Value.Length == 2 && entry.Value.All(v => v.Length > 0) && entry.Value[0].Count(c => c == '{') == entry.Value[1].Count(c => c == '{'), entry.Key);
            foreach (string command in Keys.Commands) Check.True(Strings.Table.ContainsKey("cmd." + command), "text for " + command);
            foreach (string command in Keys.Defaults.Keys) Check.True(Keys.Commands.Contains(command), "unknown default " + command);
            Check.Equal(Keys.Defaults.Count, Keys.Defaults.Values.Distinct().Count(), "default shortcuts are unique");
        }

        [Test] static void DarkSettingsAndPaletteFollowTheTheme()
        {
            using (var ui = new UiHarness(setup: s => s.Theme = "dark"))
            {
                ui.Window.ShowSettings("keys"); ui.Snapshot("dark-settings");
                ui.Window.ShowSettings("look"); ui.Settings.Theme = "custom"; ui.Window.ShowSettings("look"); ui.Snapshot("custom-colors");
                ui.Window.CloseOverlay();
            }
        }

        [Test] static void EveryCommandRuns()
        {
            using (var ui = new UiHarness())
                foreach (string command in Keys.Commands.Where(c => c != "cancel" && c != "save-close"))
                {
                    ui.Window.Run(command);
                    UiHarness.Pump();
                    if (command == "palette") ui.Snapshot("palette");
                    ui.Window.CloseOverlay();
                }
        }

        [Test] static void FitsNarrowAndUnusualSituations()
        {
            using (var ui = new UiHarness(width: 900, height: 520)) ui.Snapshot("narrow");
            using (var ui = new UiHarness(setup: s => { s.Language = "en"; s.ResultPosition = "bottom"; }, width: 1300, height: 760))
            {
                // The picture of the README, once git has answered.
                var limit = System.Diagnostics.Stopwatch.StartNew();
                while ((ui.Window.Context == null || ui.W.AuthorsPending) && limit.ElapsedMilliseconds < 3000) { System.Threading.Thread.Sleep(20); UiHarness.Pump(); }
                ui.Snapshot("readme");
            }
            using (var ui = new UiHarness(width: 1024, height: 700, setup: s => { s.UiFontSize = 18; s.EditorFontSize = 18; s.Language = "en"; })) ui.Snapshot("large-text");
            using (var ui = new UiHarness(setup: s => { s.ResultPosition = "bottom"; s.ShowRemoved = true; s.ShowWhitespace = true; })) ui.Snapshot("bottom-removed");
            using (var ui = new UiHarness(setup: s => { s.ShowBase = true; s.ListAllChanges = true; s.OnlyChanges = true; })) ui.Snapshot("base-only-changes");
            using (var ui = new UiHarness("a\nb\nc\n", "a\nc\n", "a\nB!\nc\n", "del.txt")) { Check.Equal(1, ui.W.Document.UnresolvedCount); ui.Snapshot("deleted"); }
            using (var ui = new UiHarness(null, "x\n", "y\n", "add.txt")) ui.Snapshot("no-base");
            using (var ui = new UiHarness("a\n", "a\n", "a\n", "same.txt")) { Check.Equal(0, ui.W.Document.ConflictCount); ui.Click("next".Length > 0 ? "save" : ""); ui.Snapshot("identical"); }
            using (var ui = new UiHarness("", "", "", "empty.txt")) ui.Snapshot("empty");
            using (var ui = new UiHarness(readOnly: true)) { Check.True(!ui.Button("save").IsEnabled && ui.Button("use-left") == null, "read only offers nothing to change"); ui.Snapshot("read-only"); }
            string wide = "a\n" + new string('x', 30000) + "\n漢字 😀 e\u0301 fim\n";
            using (var ui = new UiHarness(wide + "1\n", wide + "2\n", wide + "3\n", "wide.txt"))
            {
                var pane = ui.Pane(Role.Result);
                for (int k = 0; k <= 12; k++) pane.Select(new TextPos(2, k), new TextPos(2, k));
                ui.Snapshot("wide");
            }
        }

        [Test] static void ScrollingStaysSmoothOnALargeFile()
        {
            var r = new Random(4);
            var o = Enumerable.Range(0, 8000).Select(i => $"\tset value{i} = $get(^Sample(\"a\",{i}),0) ; line {i}").ToArray();
            using (var ui = new UiHarness(string.Join("\n", o), string.Join("\n", EngineTests.Mutate(r, o, 60, 9)), string.Join("\n", EngineTests.Mutate(r, o, 60, 9)), "big.mac", width: 1900, height: 1000))
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                const int frames = 60;
                for (int i = 0; i < frames; i++)
                {
                    ui.Pane(Role.Result).Wheel(-120, ModifierKeys.None);
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                }
                double perFrame = watch.Elapsed.TotalMilliseconds / frames;
                Console.WriteLine($"      {perFrame:0.0} ms per scroll step with 3 panels of 8000 lines");
                Check.True(perFrame < (Environment.GetEnvironmentVariable("CI") == null ? 33 : 150), $"{perFrame:0.0} ms per frame");
            }
        }

        /// <summary>Mashes everything at random. Nothing may throw and the document must stay consistent.</summary>
        [Test] static void SurvivesRandomUse()
        {
            var keys = new[] { Key.Up, Key.Down, Key.Left, Key.Right, Key.Home, Key.End, Key.PageUp, Key.PageDown, Key.Back, Key.Delete, Key.Enter, Key.Tab, Key.Z, Key.Y, Key.A, Key.D1, Key.D2, Key.D3, Key.D4, Key.D0, Key.E, Key.I, Key.F8 };
            for (int seed = 0; seed < 6; seed++)
                using (var ui = new UiHarness())
                {
                    var r = new Random(seed);
                    for (int step = 0; step < 350; step++)
                    {
                        string context = $"seed {seed} step {step}";
                        try
                        {
                            var panes = ui.Panes.ToList();
                            var pane = panes[r.Next(panes.Count)];
                            var point = new Point(r.NextDouble() * pane.ActualWidth, r.NextDouble() * pane.ActualHeight);
                            var modifiers = (ModifierKeys)r.Next(8);
                            switch (r.Next(9))
                            {
                                case 0: case 1: pane.Press(point, 1 + r.Next(3), modifiers & ModifierKeys.Shift); pane.Release(); break;
                                case 2: case 3:
                                    var key = keys[r.Next(keys.Length)];
                                    ui.Key(key, key == Key.Enter ? ModifierKeys.None : modifiers); // Ctrl+Enter saves and closes
                                    break;
                                case 4: ui.Pane(Role.Result).Insert(new[] { "x", "ação\n", "", "\t" }[r.Next(4)], true); break;
                                case 5: pane.Wheel(r.Next(2) == 0 ? 360 : -360, modifiers & ModifierKeys.Shift); break;
                                case 6: ui.W.Search = r.Next(2) == 0 ? "order" : ""; ui.W.Update(); break;
                                case 7:
                                    switch (r.Next(6))
                                    {
                                        case 0: ui.Settings.OnlyChanges = !ui.Settings.OnlyChanges; break;
                                        case 1: ui.Settings.ShowRemoved = !ui.Settings.ShowRemoved; break;
                                        case 2: ui.Settings.ShowBase = !ui.Settings.ShowBase; break;
                                        case 3: ui.Settings.ResultPosition = new[] { "columns", "bottom", "top" }[r.Next(3)]; break;
                                        case 4: ui.Settings.ShowList = !ui.Settings.ShowList; break;
                                        default: ui.Settings.ListAllChanges = !ui.Settings.ListAllChanges; break;
                                    }
                                    break;
                                default:
                                    var buttons = UiHarness.All<FlatButton>(ui.Window).Where(b => b.IsVisible && b.IsEnabled && new[] { "use-left", "use-right", "use-both", "use-hand", "use-suggestion", "undo", "redo", "next", "prev", "solve-easy" }.Contains(System.Windows.Automation.AutomationProperties.GetAutomationId(b))).ToList();
                                    UiHarness.Click(buttons[r.Next(buttons.Count)]);
                                    break;
                            }
                            if (ui.Window.HasOverlay) ui.Window.CloseOverlay();
                            UiHarness.Pump();
                        }
                        catch (Exception e) { throw new Exception(context, e); }
                        Check.Equal(ui.W.Document.Lines.Count, ui.W.Document.Segments.Sum(s => s.ResultCount), context);
                        Aligned(ui.W.Settings.OnlyChanges ? null : ui, context);
                    }
                }
        }

        static void Aligned(UiHarness ui, string context)
        {
            if (ui == null) return;
            try { Aligned(ui); } catch (Exception e) { throw new Exception(context, e); }
        }
    }
}
