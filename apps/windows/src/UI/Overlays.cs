using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Conflictz.Engine;
using Conflictz.IO;

namespace Conflictz.UI
{
    public sealed class DialogButton
    {
        public readonly string Text, Id;
        public readonly ButtonKind Kind;
        public readonly Action Click;
        public DialogButton(string text, ButtonKind kind, Action click, string id) { Text = text; Kind = kind; Click = click; Id = "dialog-" + id; }
    }

    /// <summary>Everything that opens over the merge: dialogs, the view menu, find, palette, settings, start page.</summary>
    public sealed partial class MainWindow
    {
        FrameworkElement overlay;
        IInputElement focusBefore;
        bool capturingKeys;

        public bool HasOverlay => overlay != null;

        void ShowOverlay(FrameworkElement content, VerticalAlignment where, UIElement focus, bool dismissible)
        {
            CloseOverlay();
            focusBefore = Keyboard.FocusedElement;
            content.HorizontalAlignment = HorizontalAlignment.Center;
            content.VerticalAlignment = where;
            var scrim = new Grid { Background = new SolidColorBrush(Color.FromArgb(120, 8, 10, 20)) };
            if (dismissible) scrim.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == scrim) CloseOverlay(); };
            scrim.Children.Add(content);
            KeyboardNavigation.SetTabNavigation(scrim, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetControlTabNavigation(scrim, KeyboardNavigationMode.Cycle);
            overlay = scrim;
            page.IsEnabled = false;
            root.Children.Add(scrim);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, (Action)(() => focus?.Focus()));
        }

        public void CloseOverlay()
        {
            if (overlay == null) return;
            root.Children.Remove(overlay);
            overlay = null;
            capturingKeys = false;
            page.IsEnabled = true;
            if (focusBefore is UIElement element && element.IsVisible) element.Focus(); else lastPane?.Focus();
        }

        void ShowDialog(string title, string text, params DialogButton[] buttons)
        {
            FlatButton first = null;
            var row = Ui.Row(8, buttons.Select(b =>
            {
                var button = new FlatButton(b.Text, null, b.Kind, () => { CloseOverlay(); b.Click?.Invoke(); }, null, b.Id);
                if (first == null || b.Kind == ButtonKind.Primary) first = button;
                return (UIElement)button;
            }).ToArray());
            row.HorizontalAlignment = HorizontalAlignment.Right;
            row.Margin = new Thickness(0, 20, 0, 0);
            var heading = Ui.Label(title, null, 3, true, true);
            var body = Ui.Label(text, Ui.Dim, 0, false, true);
            body.Margin = new Thickness(0, 8, 0, 0);
            if (text.Length == 0) body.Visibility = Visibility.Collapsed;
            var box = Ui.Box(Ui.Column(0, heading, body, row), t => t.Surface, t => t.Border, null, 10, new Thickness(24, 20, 24, 20));
            box.Width = 520;
            AutomationProperties.SetName(box, title);
            ShowOverlay(box, VerticalAlignment.Center, first, false);
        }

        // ---- View menu ----

        void ShowViewMenu(UIElement anchor)
        {
            var order = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 2, 4, 2) };
            void FillOrder(string focus)
            {
                order.Children.Clear();
                var names = settings.PanelOrder.Where(IsShownInLine).ToList();
                for (int i = 0; i < names.Count; i++)
                {
                    string name = names[i];
                    var role = Workspace.ParseRole(name);
                    var label = Ui.Label(Strings.T("role." + name), t => role == Role.Current ? t.Ours : role == Role.Incoming ? t.Theirs : t.Text, 0, true);
                    label.HorizontalAlignment = HorizontalAlignment.Center;
                    var back = new FlatButton("", "\uE76B", ButtonKind.Quiet, () => { ShiftPanel(name, -1); FillOrder("left-" + name); }, Strings.T("move.left"), "left-" + name) { Small = true, IsEnabled = i > 0 };
                    var ahead = new FlatButton("", "\uE76C", ButtonKind.Quiet, () => { ShiftPanel(name, 1); FillOrder("right-" + name); }, Strings.T("move.right"), "right-" + name) { Small = true, IsEnabled = i < names.Count - 1 };
                    var arrows = Ui.Row(2, back, ahead);
                    arrows.HorizontalAlignment = HorizontalAlignment.Center;
                    var card = Ui.Box(Ui.Column(2, label, arrows), t => t.Header, t => t.Border, null, 6, new Thickness(8, 6, 8, 4));
                    card.MinWidth = 88;
                    card.Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0);
                    order.Children.Add(card);
                    foreach (var button in new[] { back, ahead })
                        if (AutomationProperties.GetAutomationId(button) == focus) (button.IsEnabled ? button : button == back ? ahead : back).Focus();
                }
            }
            FillOrder(null);

            var places = new List<FlatButton>();
            foreach (string place in new[] { "columns", "bottom", "top" })
            {
                var button = new FlatButton(Strings.T("view.result." + place), null, ButtonKind.Plain, null, null, "result-" + place) { Active = settings.ResultPosition == place, Picture = (dc, r, c) => DrawLayout(dc, r, c, place) };
                button.Click += (s, e) =>
                {
                    settings.ResultPosition = place;
                    foreach (var other in places) other.Active = other == button;
                    FillOrder(null);
                };
                places.Add(button);
            }

            var body = Ui.Column(0,
                Section(Strings.T("view.panels")), order, Note(Strings.T("view.panels.hint")),
                Section(Strings.T("view.result")), Pad(Ui.Row(6, places.ToArray())),
                Section(Strings.T("view.compare")),
                Ui.Check(Strings.T("view.base"), settings.ShowBase, on => { settings.ShowBase = on; FillOrder(null); }, "check-base"),
                Ui.Check(Strings.T("view.removed"), settings.ShowRemoved, on => settings.ShowRemoved = on, "check-removed"),
                Section(Strings.T("view.text")),
                Ui.Check(Strings.T("view.authors"), settings.ShowAuthors, on => settings.ShowAuthors = on, "check-authors"),
                Ui.Check(Strings.T("view.only"), settings.OnlyChanges, on => settings.OnlyChanges = on, "check-only"),
                Ui.Check(Strings.T("view.ignorews"), settings.IgnoreWhitespace, on => settings.IgnoreWhitespace = on, "check-ignorews"),
                Ui.Check(Strings.T("view.showws"), settings.ShowWhitespace, on => settings.ShowWhitespace = on, "check-showws"),
                Section(Strings.T("set.behavior")),
                Ui.Check(Strings.T("view.list"), settings.ShowList && listSplit.Children.Contains(listHost), ShowList, "check-list"),
                Ui.Check(Strings.T("view.advance"), settings.AutoAdvance, on => settings.AutoAdvance = on, "check-advance"));
            Ui.Drop(anchor, body, alignRight: true);
        }

        static FrameworkElement Section(string text)
        {
            var label = Ui.Label(text, Ui.Dim, -1, true);
            label.Margin = new Thickness(8, 10, 8, 4);
            return label;
        }

        static FrameworkElement Note(string text)
        {
            var label = Ui.Label(text, Ui.Dim, -1, false, true);
            label.Margin = new Thickness(8, 2, 8, 0);
            return label;
        }

        static FrameworkElement Pad(FrameworkElement element) { element.Margin = new Thickness(4, 2, 4, 2); return element; }

        // ---- Find ----

        TextBox findBox;
        TextBlock findCount;

        void ShowFind()
        {
            if (findHost.Child == null || !(findBox?.IsVisible ?? false))
            {
                findBox = Ui.Input(w.Search, 260, "find-box");
                AutomationProperties.SetName(findBox, Strings.T("find"));
                findCount = Ui.Label("", Ui.Dim);
                findCount.MinWidth = 110;
                findBox.TextChanged += (s, e) => { w.Search = findBox.Text; w.Update(); FindNext(0); };
                findBox.PreviewKeyDown += (s, e) => { if (e.Key == Key.Enter) { FindNext((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1); e.Handled = true; } };
                findHost.Child = Ui.Box(Ui.Row(8, findBox, new FlatButton("", "\uE70E", ButtonKind.Plain, () => FindNext(-1), "Shift+F3"), new FlatButton("", "\uE70D", ButtonKind.Plain, () => FindNext(1), "F3"),
                    findCount, new FlatButton("", "\uE711", ButtonKind.Quiet, HideFind, Strings.T("close") + " (Esc)")), t => t.Surface, t => t.Border, null, 6, new Thickness(8, 6, 8, 6));
                findHost.Margin = new Thickness(0, 0, 0, 6);
                findHost.Visibility = Visibility.Visible;
            }
            string selected = lastPane?.SelectedText ?? "";
            if (selected.Length > 0 && selected.IndexOf('\n') < 0) findBox.Text = selected;
            findBox.Focus();
            findBox.SelectAll();
        }

        void HideFind()
        {
            findHost.Visibility = Visibility.Collapsed;
            findHost.Child = null;
            w.Search = "";
            w.Update();
            lastPane?.Focus();
        }

        /// <summary>Moves to a match in the panel last used. Direction 0 stays on the current match while typing.</summary>
        void FindNext(int direction)
        {
            if (lastPane == null || findCount == null) return;
            var found = new List<TextPos>();
            if (w.Search.Length > 0)
            {
                var lines = w.LinesOf(lastPane.Role);
                for (int i = 0; i < lines.Count; i++)
                    for (int at = lines[i].IndexOf(w.Search, StringComparison.CurrentCultureIgnoreCase); at >= 0; at = at + w.Search.Length <= lines[i].Length ? lines[i].IndexOf(w.Search, at + w.Search.Length, StringComparison.CurrentCultureIgnoreCase) : -1)
                        found.Add(new TextPos(i, at));
            }
            if (found.Count == 0) { findCount.Text = w.Search.Length == 0 ? "" : Strings.T("find.none"); return; }
            var caret = lastPane.Caret;
            var start = new TextPos(caret.Line, Math.Max(0, caret.Column - w.Search.Length));
            int index = direction < 0 ? found.FindLastIndex(p => p < start) : found.FindIndex(p => direction == 0 ? !(p < start) : p > start);
            if (index < 0) index = direction < 0 ? found.Count - 1 : 0;
            findCount.Text = Strings.T("find.count", index + 1, found.Count);
            lastPane.Select(found[index], new TextPos(found[index].Line, found[index].Column + w.Search.Length));
        }

        // ---- Palette ----

        void ShowPalette()
        {
            var box = Ui.Input("", 520, "palette-box");
            AutomationProperties.SetName(box, Strings.T("palette"));
            var list = new StackPanel();
            int selected = 0;
            List<string> shown = null;
            void Fill()
            {
                string query = box.Text.Trim();
                shown = Keys.Commands.Where(c => c != "palette" && Strings.T("cmd." + c).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
                selected = Math.Max(0, Math.Min(shown.Count - 1, selected));
                list.Children.Clear();
                for (int i = 0; i < shown.Count; i++)
                {
                    string command = shown[i];
                    list.Children.Add(new FlatButton(Strings.T("cmd." + command), null, ButtonKind.Quiet, () => { CloseOverlay(); Run(command); })
                    { LeftAligned = true, Hint = Keys.Show(Keys.For(settings, command)), Active = i == selected, HorizontalAlignment = HorizontalAlignment.Stretch, Focusable = false });
                }
                if (shown.Count == 0) list.Children.Add(Note(Strings.T("palette.none")));
            }
            Fill();
            box.TextChanged += (s, e) => { selected = 0; Fill(); };
            box.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down || e.Key == Key.Up)
                {
                    selected += e.Key == Key.Down ? 1 : -1;
                    Fill();
                    if (shown.Count > 0) ((FrameworkElement)list.Children[selected]).BringIntoView();
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter && shown.Count > 0)
                {
                    string command = shown[selected];
                    CloseOverlay();
                    Run(command);
                    e.Handled = true;
                }
            };
            var scroll = Ui.Scroll(list);
            scroll.MaxHeight = 380;
            scroll.Margin = new Thickness(0, 8, 0, 0);
            var panel = Ui.Box(Ui.Column(0, box, scroll), t => t.Surface, t => t.Border, null, 10, new Thickness(10));
            panel.Margin = new Thickness(0, 70, 0, 0);
            ShowOverlay(panel, VerticalAlignment.Top, box, true);
        }

        // ---- Settings ----

        void ShowSettings() => ShowSettings("look");

        public void ShowSettings(string section)
        {
            var body = new StackPanel { Margin = new Thickness(22, 4, 22, 18) };
            var tabs = new List<FlatButton>();
            var scroll = Ui.Scroll(body);
            void Open(string name)
            {
                body.Children.Clear();
                capturingKeys = false;
                foreach (var tab in tabs) tab.Active = AutomationProperties.GetAutomationId(tab) == "tab-" + name;
                foreach (var element in SettingsPage(name, () => Refresh(name))) body.Children.Add(element);
                scroll.ScrollToTop();
            }
            // Rebuilds the page in place: jumping to the top would lose what was just clicked.
            void Refresh(string name)
            {
                double at = scroll.VerticalOffset;
                Open(name);
                scroll.UpdateLayout();
                scroll.ScrollToVerticalOffset(at);
            }
            foreach (string name in new[] { "look", "editor", "behavior", "keys", "integration" })
                tabs.Add(new FlatButton(Strings.T("set." + name), null, ButtonKind.Quiet, () => Open(name), null, "tab-" + name) { LeftAligned = true, HorizontalAlignment = HorizontalAlignment.Stretch });
            Open(section);
            var side = Ui.Box(Ui.Column(2, tabs.ToArray()), t => t.Header, t => t.Border, new Thickness(0, 0, 1, 0), 0, new Thickness(8, 10, 8, 10));
            var title = Ui.Label(Strings.T("settings"), null, 3, true);
            var close = new FlatButton(Strings.T("close"), null, ButtonKind.Primary, CloseOverlay, null, "settings-close");
            var star = StarButton();
            star.Margin = new Thickness(0, 0, 8, 0);
            var head = Ui.Box(Ui.Columns("* auto auto", title, star, close), t => t.Surface, t => t.Border, new Thickness(0, 0, 0, 1), 0, new Thickness(18, 10, 12, 10));
            var dock = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            dock.Children.Add(head);
            dock.Children.Add(Ui.Columns("190 *", side, scroll));
            var panel = Ui.Box(dock, t => t.Surface, t => t.Border, null, 10, new Thickness(1));
            panel.Width = Math.Min(820, Math.Max(620, ActualWidth - 60));
            panel.Height = Math.Min(620, Math.Max(400, ActualHeight - 90));
            dock.Clip = new RectangleGeometry(new Rect(0, 0, panel.Width - 4, panel.Height - 4), 9, 9);
            ShowOverlay(panel, VerticalAlignment.Center, close, true);
        }

        static FrameworkElement Field(string text, FrameworkElement control)
        {
            var label = Ui.Label(text, null, 0, false, true);
            label.Margin = new Thickness(0, 0, 12, 0);
            control.HorizontalAlignment = HorizontalAlignment.Right;
            AutomationProperties.SetHelpText(control, text);
            var grid = Ui.Columns("* auto", label, control);
            grid.Margin = new Thickness(0, 10, 0, 0);
            return grid;
        }

        static List<KeyValuePair<string, string>> Options(params string[] pairs)
        {
            var list = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < pairs.Length; i += 2) list.Add(new KeyValuePair<string, string>(pairs[i], pairs[i + 1]));
            return list;
        }

        static List<KeyValuePair<string, string>> codeFonts;

        static List<KeyValuePair<string, string>> FontOptions(bool code)
        {
            var list = Options("", Strings.T("set.default") + " (" + Theme.DefaultFontName + ")");
            var names = Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase);
            if (!code) { list.AddRange(names.Select(n => new KeyValuePair<string, string>(n, n))); return list; }
            if (codeFonts == null) codeFonts = names.Where(Theme.IsMonospaced).Select(n => new KeyValuePair<string, string>(n, n)).ToList();
            list.AddRange(codeFonts);
            return list;
        }

        IEnumerable<FrameworkElement> SettingsPage(string name, Action refresh)
        {
            switch (name)
            {
                case "look":
                    yield return Field(Strings.T("set.language"), Ui.Choice(Options("pt-br", "Português (Brasil)", "en", "English"), settings.Language, v => { settings.Language = v; ShowSettings("look"); }, "language"));
                    yield return Field(Strings.T("set.uifont"), Ui.Choice(FontOptions(false), settings.UiFont, v => settings.UiFont = v, "ui-font"));
                    yield return Field(Strings.T("set.uisize"), Ui.Number(settings.UiFontSize, 10, 22, v => settings.UiFontSize = v, "ui-size"));
                    var cards = new List<ThemeCard>();
                    yield return Heading(Strings.T("set.theme"));
                    yield return ThemeCards(cards, refresh, new[] { "system" }.Concat(Palettes.All.Where(p => p.Name == null).Select(p => p.Id)).Concat(new[] { "custom" }));
                    if (Theme.IdOf(settings) == "custom")
                    {
                        yield return Heading(Strings.T("set.colors"));
                        foreach (string token in Theme.CustomTokens) yield return ColorField(token);
                        yield return new FlatButton(Strings.T("set.reset"), null, ButtonKind.Plain, () => { settings.ResetCustomColors(); refresh(); }) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
                    }
                    foreach (bool dark in new[] { true, false })
                    {
                        yield return Heading(Strings.T(dark ? "set.themes.dark" : "set.themes.light"));
                        yield return ThemeCards(cards, refresh, Palettes.All.Where(p => p.Name != null && p.Dark == dark).Select(p => p.Id));
                    }
                    break;
                case "editor":
                    yield return Field(Strings.T("set.font"), Ui.Choice(FontOptions(true), settings.EditorFont, v => settings.EditorFont = v, "code-font"));
                    yield return Field(Strings.T("set.size"), Ui.Number(settings.EditorFontSize, 8, 32, v => settings.EditorFontSize = v, "code-size"));
                    yield return Field(Strings.T("set.tab"), Ui.Number(settings.TabSize, 1, 16, v => settings.TabSize = v, "tab-size"));
                    var tabs = Ui.Input(string.Join(", ", settings.TabSizes.Select(p => p.Key + "=" + p.Value)), 230, "tab-sizes");
                    tabs.TextChanged += (s, e) => settings.TabSizes = ParseTabs(tabs.Text);
                    yield return Field(Strings.T("set.tabs"), tabs);
                    var hint = Note(Strings.T("set.tabs.hint"));
                    hint.Margin = new Thickness(0, 4, 0, 0);
                    hint.HorizontalAlignment = HorizontalAlignment.Right;
                    yield return hint;
                    break;
                case "behavior":
                    yield return Field(Strings.T("set.window"), Ui.Choice(Options("default", Strings.T("window.default"), "maximized", Strings.T("window.maximized"), "fullscreen", Strings.T("window.fullscreen")), settings.WindowMode, v => settings.WindowMode = v, "window-mode"));
                    foreach (var check in new[]
                    {
                        Ui.Check(Strings.T("view.advance"), settings.AutoAdvance, on => settings.AutoAdvance = on, "set-advance"),
                        Ui.Check(Strings.T("set.backup"), settings.Backup, on => settings.Backup = on, "set-backup"),
                        Ui.Check(Strings.T("set.hardware"), settings.HardwareRendering, on => settings.HardwareRendering = on, "set-hardware"),
                    })
                    {
                        check.Margin = new Thickness(-12, 6, 0, 0);
                        yield return check;
                    }
                    break;
                case "keys":
                    var about = Note(Strings.T("set.keys.hint"));
                    about.Margin = new Thickness(0, 10, 0, 4);
                    yield return about;
                    foreach (string command in Keys.Commands) yield return KeyField(command, refresh);
                    yield return new FlatButton(Strings.T("set.reset"), null, ButtonKind.Plain, () => { settings.ResetKeyBindings(); refresh(); }) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
                    break;
                default:
                    foreach (var element in IntegrationRows(refresh)) yield return element;
                    break;
            }
        }

        /// <summary>Title of a group in a settings page, lined up with its fields.</summary>
        static FrameworkElement Heading(string text)
        {
            var label = Section(text);
            label.Margin = new Thickness(0, 20, 0, 8);
            return label;
        }

        /// <summary>Themes to click. The cards of all groups share a list, so that only one of them looks chosen.</summary>
        FrameworkElement ThemeCards(List<ThemeCard> all, Action refresh, IEnumerable<string> ids)
        {
            var panel = new WrapPanel();
            foreach (string id in ids)
            {
                var card = new ThemeCard(id, Palettes.Find(id)?.Title ?? Strings.T("theme." + id),
                    () => id == "system" ? new[] { Theme.Create("light", settings), Theme.Create("dark", settings) } : new[] { Theme.Create(id, settings) },
                    () =>
                    {
                        // The custom theme brings its color fields along.
                        bool fields = (Theme.IdOf(settings) == "custom") != (id == "custom");
                        settings.Theme = id;
                        if (fields) { refresh(); return; }
                        foreach (var other in all) other.Active = other.Id == id;
                    }) { Active = Theme.IdOf(settings) == id };
                all.Add(card);
                panel.Children.Add(card);
            }
            return panel;
        }

        static Dictionary<string, int> ParseTabs(string text)
        {
            var map = new Dictionary<string, int>();
            foreach (string part in text.Split(',', ';', ' '))
            {
                var pair = part.Split('=', ':');
                string extension = pair[0].Trim().TrimStart('.').ToLowerInvariant();
                if (pair.Length == 2 && extension.Length > 0 && int.TryParse(pair[1].Trim(), out int size) && size >= 1) map[extension] = Math.Min(16, size);
            }
            return map;
        }

        FrameworkElement ColorField(string token)
        {
            var box = Ui.Input(Theme.ToHex(Theme.Current.Token(token)), 90, "color-" + token);
            var swatch = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            void Paint() { swatch.Background = Theme.Current.Brush(Theme.Current.Token(token)); swatch.BorderBrush = Theme.Current.Brush(Theme.Current.Border); }
            Paint();
            box.TextChanged += (s, e) => { if (Theme.TryHex(box.Text, out var color)) { settings.SetCustomColor(token, Theme.ToHex(color)); Paint(); } };
            swatch.MouseLeftButtonUp += (s, e) =>
            {
                var now = Theme.Current.Token(token);
                using (var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(now.R, now.G, now.B) })
                    if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) box.Text = Theme.ToHex(Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B));
            };
            return Field(Strings.T("color." + token), Ui.Row(8, swatch, box));
        }

        FrameworkElement KeyField(string command, Action refresh)
        {
            string chord = Keys.For(settings, command);
            string Shown() => chord.Length == 0 ? Strings.T("set.keys.none") : Keys.Show(chord);
            var button = new FlatButton(Shown(), null, ButtonKind.Plain, null, null, "key-" + command) { Width = 170 };
            bool capturing = false;
            void Stop() { capturing = capturingKeys = false; button.Text = Shown(); button.Active = false; }
            button.Click += (s, e) => { capturing = capturingKeys = true; button.Text = Strings.T("set.keys.press"); button.Active = true; };
            button.LostKeyboardFocus += (s, e) => { if (capturing) Stop(); };
            button.PreviewKeyDown += (s, e) =>
            {
                if (!capturing) return;
                e.Handled = true;
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Escape) { Stop(); return; }
                if (key == Key.Back && Keyboard.Modifiers == ModifierKeys.None) { Stop(); settings.SetKeyBinding(command, ""); refresh(); return; }
                string pressed = Keys.Chord(key, Keyboard.Modifiers);
                if (pressed.Length == 0 || !Keys.CanBind(pressed)) return;
                Stop();
                settings.SetKeyBinding(command, pressed);
                refresh();
            };
            string taken = chord.Length == 0 ? null : Keys.Commands.FirstOrDefault(c => c != command && Keys.For(settings, c) == chord);
            var undo = new FlatButton("", "\uE7A7", ButtonKind.Quiet, () => { settings.SetKeyBinding(command, null); refresh(); }, Strings.T("set.reset")) { Visibility = settings.KeyBindings.ContainsKey(command) ? Visibility.Visible : Visibility.Hidden };
            var field = Field(Strings.T("cmd." + command), Ui.Row(4, button, undo));
            field.Margin = new Thickness(0, 5, 0, 0);
            if (taken == null) return field;
            var warning = Ui.Label(Strings.T("set.keys.taken", Strings.T("cmd." + taken)), t => t.Warn, -1, false, true);
            return Ui.Column(0, field, warning);
        }

        // ---- Integration ----

        IEnumerable<FrameworkElement> IntegrationRows(Action refresh)
        {
            FrameworkElement Card(string id, bool on, string title, string text, string enable, Action turnOn, Action turnOff)
            {
                var button = new FlatButton(on ? Strings.T("remove") : enable, null, on ? ButtonKind.Plain : ButtonKind.Primary, () =>
                {
                    try { if (on) turnOff(); else turnOn(); }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException) { MessageBox.Show(this, Strings.T("setup.failed", e.Message), "conflictz"); }
                    refresh();
                }, null, id);
                var body = Ui.Label(text, Ui.Dim, -1, false, true);
                var heading = Ui.Label(title, t => on ? t.Ok : t.Text, 0, true, true);
                var texts = Ui.Column(2, heading, body);
                texts.Margin = new Thickness(0, 0, 14, 0);
                var box = Ui.Box(Ui.Columns("* auto", texts, button), t => t.Header, t => t.Border, null, 8, new Thickness(14, 10, 12, 10));
                box.Margin = new Thickness(0, 10, 0, 0);
                return box;
            }
            bool installed = Integration.IsInstalled(), git = Integration.IsGitTool(), menu = Integration.IsInMenu();
            if (!installed)
                yield return Card("setup-install", false, Strings.T(File.Exists(Integration.InstalledExe) ? "install.update" : "install.off", Integration.Version), Strings.T("install.text", Integration.InstallDirectory) + (Integration.HasFormer ? " " + Strings.T("install.former") : ""),
                    Strings.T(File.Exists(Integration.InstalledExe) ? "install.update.yes" : "install.enable"), () => Integration.Install(Strings.T("menu.entry")), null);
            yield return Card("setup-git", git, Strings.T(git ? "git.on" : "git.off"), Strings.T(git ? "git.on.text" : "git.off.text"), Strings.T("git.enable"), () => Integration.EnableGitTool(), Integration.DisableGitTool);
            yield return Card("setup-menu", menu, Strings.T(menu ? "menu.on" : "menu.off"), Strings.T("menu.text"), Strings.T("menu.enable"), () => Integration.AddToMenu(Strings.T("menu.entry")), Integration.RemoveFromMenu);
        }

        // ---- Start page ----

        string homeRepository;

        void ShowHome(string notice, bool warning = true)
        {
            openedFromHome = false;
            var column = new StackPanel { Width = 620, Margin = new Thickness(24, 48, 24, 32) };
            var title = Ui.Label(Strings.T("home.title"), null, 11, true);
            var text = Ui.Label(Strings.T("home.text"), Ui.Dim, 1, false, true);
            text.Margin = new Thickness(0, 6, 0, 18);
            var file = new FlatButton(Strings.T("home.file"), "\uE8E5", ButtonKind.Primary, PickFile, null, "open-file");
            var repository = new FlatButton(Strings.T("home.repo"), "\uE8B7", ButtonKind.Plain, PickRepository, null, "open-repository");
            var drop = Ui.Label(Strings.T("home.drop"), Ui.Dim);
            var gearButton = new FlatButton(Strings.T("settings"), "\uE713", ButtonKind.Quiet, ShowSettings, null, "settings");
            column.Children.Add(title);
            column.Children.Add(text);
            column.Children.Add(Ui.Row(10, file, repository, drop));
            if (notice != null)
            {
                var message = Ui.Label(notice, t => warning ? t.Warn : t.Ok, 0, true, true);
                message.Margin = new Thickness(0, 18, 0, 0);
                AutomationProperties.SetAutomationId(message, "notice");
                column.Children.Add(message);
            }
            homeRepository = homeRepository ?? CurrentRepository();
            var files = homeRepository == null ? null : Git.ConflictedFiles(homeRepository);
            if (files != null && files.Count > 0)
            {
                column.Children.Add(HomeSection(Strings.T("home.repo.some", homeRepository)));
                foreach (string path in files)
                {
                    string shown = path.StartsWith(homeRepository, StringComparison.OrdinalIgnoreCase) ? path.Substring(homeRepository.Length).TrimStart('\\', '/') : path;
                    column.Children.Add(new FlatButton(shown, "\uE7BA", ButtonKind.Plain, () => OpenFile(path), null, "file:" + Path.GetFileName(path)) { LeftAligned = true, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 6, 0, 0) });
                }
            }
            column.Children.Add(HomeSection(Strings.T("home.setup")));
            foreach (var row in IntegrationRows(() => ShowHome(null))) column.Children.Add(row);
            var links = Ui.Row(4, gearButton, StarButton());
            links.Margin = new Thickness(-12, 16, 0, 0);
            column.Children.Add(links);
            page.Child = Ui.Scroll(column);
        }

        static FlatButton StarButton() => new FlatButton(Strings.T("star"), "\uE734", ButtonKind.Quiet, Integration.OpenProjectPage, Strings.T("star.tip"), "star");

        static FrameworkElement HomeSection(string text)
        {
            var label = Ui.Label(text, null, 1, true);
            label.Margin = new Thickness(0, 28, 0, 2);
            return label;
        }

        static string CurrentRepository()
        {
            string root = Git.Run(Environment.CurrentDirectory, "rev-parse", "--show-toplevel");
            return root == null ? null : Path.GetFullPath(root);
        }

        void PickFile()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = Strings.T("home.file"), InitialDirectory = homeRepository };
            if (dialog.ShowDialog(this) == true) OpenFile(dialog.FileName);
        }

        void PickRepository()
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = Strings.T("home.repo"), SelectedPath = homeRepository ?? "", ShowNewFolderButton = false })
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) OpenRepository(dialog.SelectedPath);
        }

        public void OpenRepository(string path)
        {
            var files = Git.ConflictedFiles(path);
            homeRepository = files == null ? null : Path.GetFullPath(Git.Run(path, "rev-parse", "--show-toplevel"));
            ShowHome(files == null ? Strings.T("home.repo.not", path) : files.Count == 0 ? Strings.T("home.repo.none", homeRepository) : null, files == null);
        }

        public void OpenFile(string path)
        {
            try
            {
                if (Directory.Exists(path)) { OpenRepository(path); return; }
                var opened = Session.Open(new Cli { Result = path, SingleFile = true });
                ShowMerge(opened);
                openedFromHome = true;
            }
            catch (NoConflictException) { ShowHome(Strings.T("home.noconflict", Path.GetFileName(path)), false); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { ShowHome(Strings.T("home.unreadable", Path.GetFileName(path), e.Message)); }
        }

        /// <summary>Message for a launch on a file that turned out to have no conflict.</summary>
        public void TellNoConflict(string path) => ShowHome(Strings.T("home.noconflict", Path.GetFileName(path)), false);

        protected override void OnDrop(DragEventArgs e)
        {
            base.OnDrop(e);
            if (session == null && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) OpenFile(files[0]);
        }

        // ---- Deleted on one side ----

        void ShowDeletion()
        {
            w = null;
            string name = Path.GetFileName(session.ResultPath);
            string Label(Side side) => (side == Side.Current ? git?.CurrentBranch : git?.IncomingBranch) ?? Strings.T(side == Side.Current ? "role.current" : "role.incoming");
            var gone = session.DeletedInCurrent ? Side.Current : Side.Incoming;
            var kept = session.DeletedInCurrent ? Side.Incoming : Side.Current;
            var column = new StackPanel { Width = 620, Margin = new Thickness(24, 60, 24, 32) };
            column.Children.Add(Ui.Label(Strings.T("deleted.title", name), null, 7, true, true));
            var text = Ui.Label(session.Survivor == null ? Strings.T("deleted.both") : Strings.T("deleted.text", Label(gone), Label(kept)), Ui.Dim, 1, false, true);
            text.Margin = new Thickness(0, 6, 0, 18);
            column.Children.Add(text);
            void Settle(bool keep, bool sure = false)
            {
                bool done;
                try
                {
                    if (keep && !sure && session.SurvivorHasMarkers())
                    {
                        ShowDialog(Strings.T("dlg.stray.title"), Strings.T("deleted.stray"), new DialogButton(Strings.T("cancel"), ButtonKind.Primary, null, "keep"), new DialogButton(Strings.T("deleted.keep"), ButtonKind.Plain, () => Settle(true, true), "keep-anyway"));
                        return;
                    }
                    if (keep) session.KeepSurvivor();
                    done = keep ? Git.Add(session.ResultPath) : Git.Remove(session.ResultPath);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { ShowDialog(Strings.T("dlg.failed.title"), e.Message, new DialogButton(Strings.T("close"), ButtonKind.Primary, null, "ok")); return; }
                if (!done) { TellGitFailed(keep ? "add" : "rm"); return; }
                ExitCode = 0;
                Leave();
            }
            bool allowed = !session.Cli.ReadOnly;
            column.Children.Add(Ui.Row(10,
                session.Survivor == null ? null : new FlatButton(Strings.T("deleted.keep"), null, ButtonKind.Tinted, () => Settle(true), null, "keep-file") { Tone = () => kept == Side.Current ? Theme.Current.Ours : Theme.Current.Theirs, IsEnabled = allowed },
                new FlatButton(Strings.T("deleted.remove"), null, ButtonKind.Tinted, () => Settle(false), null, "remove-file") { Tone = () => gone == Side.Current ? Theme.Current.Ours : Theme.Current.Theirs, IsEnabled = allowed },
                new FlatButton(Strings.T("cancel"), null, ButtonKind.Plain, Leave, null, "cancel")));
            var note = Ui.Label(Strings.T("deleted.note"), Ui.Dim, -1, false, true);
            note.Margin = new Thickness(0, 14, 0, 0);
            column.Children.Add(note);
            page.Child = column;
        }

        // ---- Binary files ----

        void ShowBinary()
        {
            w = null;
            var column = new StackPanel { Width = 620, Margin = new Thickness(24, 60, 24, 32) };
            column.Children.Add(Ui.Label(Strings.T("binary.title"), null, 9, true));
            var text = Ui.Label(Path.GetFileName(session.ResultPath) + ". " + Strings.T("binary.text"), Ui.Dim, 1, false, true);
            text.Margin = new Thickness(0, 6, 0, 18);
            column.Children.Add(text);
            FlatButton Pick(TextFile file, string role, Func<Color> tone) => new FlatButton(Strings.T("use", Strings.T("binary.size", Strings.T(role), file.Bytes.Length)), null, ButtonKind.Tinted, () =>
                Store(() => session.SaveBytes(file.Bytes, false, settings.Backup), () => Store(() => session.SaveBytes(file.Bytes, true, settings.Backup), null, null, () => Finish(true, true)), null, () => Finish(true, true)), null, "binary-" + role)
            { Tone = tone, IsEnabled = !session.Cli.ReadOnly };
            column.Children.Add(Ui.Row(10, Pick(session.Current, "role.current", () => Theme.Current.Ours), Pick(session.Incoming, "role.incoming", () => Theme.Current.Theirs), new FlatButton(Strings.T("cancel"), null, ButtonKind.Plain, Leave, null, "cancel")));
            page.Child = column;
        }
    }
}
