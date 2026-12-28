using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Conflictz.Engine;
using Conflictz.IO;

namespace Conflictz.UI
{
    public sealed partial class MainWindow : Window
    {
        readonly Settings settings;
        readonly Grid root = new Grid();
        readonly Border page = new Border();
        readonly Dictionary<string, Action> commands;
        Session session;
        Workspace w;
        bool closeConfirmed, formatChanged, openedFromHome, shortBars, caretMoved;
        string layoutShown, textShown, themeShown;

        /// <summary>What the process returns to git: 0 only after a save with nothing left open.</summary>
        public int ExitCode { get; private set; }
        public Workspace Workspace => w;
        public Session Session => session;

        // Parts of the merge view that change while it is open.
        FlatButton previous, next, counter, easy, swap, columnsLayout, bottomLayout, view, gear, encoding, eol, position, saveOnly, saveClose, cancel, listConflicts, listAll;
        TextBlock fileTitle, operation, state, hint;
        Border panesHost, findHost, listHost, statusDot;
        readonly List<CodePane> panes = new List<CodePane>();
        readonly Dictionary<Role, PaneHeader> headers = new Dictionary<Role, PaneHeader>();
        CodePane lastPane;
        GitContext git;
        DispatcherTimer flash;

        public MainWindow(Settings settings, Session session)
        {
            this.settings = settings;
            Strings.Language = settings.Language;
            Theme.Apply(settings);
            Title = "conflictz";
            MinWidth = 900;
            MinHeight = 480;
            Content = root;
            root.Children.Add(page);
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            commands = BuildCommands();
            RestorePlacement();
            ApplyTheme();
            settings.Changed += OnSettingsChanged;
            Theme.Changed += ApplyTheme;
            AllowDrop = true;
            if (session != null) { ExitCode = 1; ShowMerge(session); }
            else ShowHome(null);
        }

        // ---- Window ----

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        void ApplyTheme()
        {
            Background = Theme.Current.Brush(Theme.Current.Background);
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            int Ref(Color c) => c.R | c.G << 8 | c.B << 16;
            int dark = Theme.Current.Dark ? 1 : 0, caption = Ref(Theme.Current.Surface), ink = Ref(Theme.Current.Text);
            DwmSetWindowAttribute(handle, 20, ref dark, 4);
            // The title bar in the colors of the theme. Windows 10 does not know these two and ignores them.
            DwmSetWindowAttribute(handle, 35, ref caption, 4);
            DwmSetWindowAttribute(handle, 36, ref ink, 4);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ApplyTheme();
            (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(OnMessage);
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnSystemPreference;
        }

        /// <summary>WPF ignores sideways wheel messages, which is how touchpads scroll horizontally.</summary>
        IntPtr OnMessage(IntPtr window, int message, IntPtr high, IntPtr low, ref bool handled)
        {
            const int MouseHorizontalWheel = 0x020E;
            if (message != MouseHorizontalWheel || w == null || overlay != null) return IntPtr.Zero;
            int delta = (short)((long)high >> 16);
            (panes.FirstOrDefault(p => p.IsMouseOver) ?? lastPane)?.Wheel(-delta, ModifierKeys.Shift);
            handled = true;
            return new IntPtr(1);
        }

        void OnSystemPreference(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && Theme.IdOf(settings) == "system") Dispatcher.BeginInvoke((Action)(() => { Theme.Apply(settings); RefreshPainter(); }));
        }

        void RestorePlacement()
        {
            var area = SystemParameters.WorkArea;
            Width = Math.Min(1500, area.Width * 0.92);
            Height = Math.Min(940, area.Height * 0.92);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            var saved = settings.Window;
            if (saved != null)
            {
                var place = new Rect(saved[0], saved[1], Math.Max(MinWidth, saved[2]), Math.Max(MinHeight, saved[3]));
                var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                // A monitor may be gone since last time; the title bar has to be reachable.
                var title = new Rect(place.X + 40, place.Y, Math.Max(1, place.Width - 80), 30);
                title.Intersect(screens);
                if (!title.IsEmpty && title.Width > 60 && title.Height > 20)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Left = place.X; Top = place.Y; Width = place.Width; Height = place.Height;
                }
                if (saved[4] == 1) WindowState = WindowState.Maximized;
            }
            if (settings.WindowMode == "maximized") WindowState = WindowState.Maximized;
            if (settings.WindowMode == "fullscreen") { WindowStyle = WindowStyle.None; WindowState = WindowState.Maximized; }
        }

        void SavePlacement()
        {
            var place = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (place.IsEmpty || double.IsNaN(place.X)) return;
            settings.Window = new[] { place.X, place.Y, place.Width, place.Height, WindowState == WindowState.Maximized && WindowStyle != WindowStyle.None ? 1.0 : 0 };
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel) return;
            if (!closeConfirmed && HasUnsaved)
            {
                e.Cancel = true;
                ConfirmDiscard(() => { closeConfirmed = true; Close(); });
                return;
            }
            settings.Changed -= OnSettingsChanged;
            SavePlacement();
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            Theme.Changed -= ApplyTheme;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnSystemPreference;
        }

        bool HasUnsaved => w != null && !w.ReadOnly && (w.Document.Dirty || formatChanged);

        // ---- Merge view ----

        void ShowMerge(Session opened)
        {
            session = opened;
            formatChanged = false;
            git = null;
            layoutShown = null;
            caretMoved = false;
            Title = session.Cli.Title ?? Path.GetFileName(session.ResultPath) + " - conflictz";
            if (session.IsDeletion) { ShowDeletion(); LoadGit(); return; }
            if (session.IsBinary) { ShowBinary(); LoadGit(); return; }

            w = new Workspace(settings, new MergeDocument(session.Input), Path.GetFileName(session.ResultPath), session.Cli.ReadOnly);
            if (session.Continues) { w.WholeCurrent = Merger.SplitLines(session.Current.Text); w.WholeIncoming = Merger.SplitLines(session.Incoming.Text); }
            w.HookScrolling();
            SetNames();
            w.Updated += UpdateBars;
            page.Child = BuildMergeView();
            BuildPanes();
            textShown = TextSignature();
            themeShown = ThemeSignature();
            UpdateBars();
            LoadGit();
            // The first reveal needs real sizes, so it waits for the first layout.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() =>
            {
                if (w == null) return;
                var first = w.Document.Segments.FirstOrDefault(s => s.IsUnresolved) ?? w.Document.Segments.FirstOrDefault(s => s.Kind == SegmentKind.Change);
                if (first != null) w.Activate(first.Id, true);
                (lastPane ?? panes.FirstOrDefault(p => p.Role == Role.Result))?.Focus();
                if (session.LooksFinished && !w.ReadOnly) AskAboutFinished();
                if (session.LooksBroken && !w.ReadOnly) AskAboutBroken();
            }));
        }

        /// <summary>Branch and commit names arrive a moment later; the merge never waits for git.</summary>
        void LoadGit()
        {
            var loading = session;
            string directory = loading.Cli.Repo ?? Path.GetDirectoryName(loading.ResultPath);
            Task.Run(() => Git.Describe(directory)).ContinueWith(task => Dispatcher.BeginInvoke((Action)(() =>
            {
                if (session != loading || task.Status != TaskStatus.RanToCompletion || task.Result == null) return;
                git = task.Result;
                if (session.IsDeletion && overlay == null) ShowDeletion();
                if (w == null) return;
                SetNames();
                foreach (var header in headers.Values) header.Update();
                w.Update();
                LoadAuthors(loading, w, git);
            })));
        }

        /// <summary>
        /// Asks git who wrote the lines of each side. Works on copies: the text on screen is
        /// matched to the version git knows, so partly resolved files are fine too.
        /// </summary>
        void LoadAuthors(Session loading, Workspace target, GitContext context)
        {
            var input = target.Document.Input;
            target.AuthorsPending = true;
            var sides = new[] { Side.Current, Side.Incoming }.Select(side => Task.Run(() =>
            {
                string revision = side == Side.Current ? context.CurrentRevision : context.IncomingRevision;
                var lines = Blame.Lines(context, revision, loading.ResultPath, side == Side.Current ? input.Current : input.Incoming);
                bool gone = input.Segments.Any(s => s.Kind == SegmentKind.Change && s.BaseCount > 0 && s.Touches(side) && s.Count(side) == 0);
                var removals = gone ? Blame.Removals(context, revision, loading.ResultPath, input.Base) : null;
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    if (w != target) return;
                    target.SetAuthors(side, lines, removals);
                    target.Update();
                }));
            })).ToArray();
            Task.WhenAll(sides).ContinueWith(_ => Dispatcher.BeginInvoke((Action)(() => { target.AuthorsPending = false; if (w == target) target.Update(); })));
        }

        static bool IsGeneric(string label) => string.IsNullOrWhiteSpace(label) || new[] { "HEAD", "LOCAL", "REMOTE", "CURRENT", "INCOMING", "OURS", "THEIRS", "ATUAL", "RECEBIDO" }.Contains(label.Trim().ToUpperInvariant());

        void SetNames()
        {
            string Pick(params string[] names) => names.FirstOrDefault(n => !IsGeneric(n));
            w.CurrentName = Pick(session.Cli.CurrentLabel, git?.CurrentBranch, session.CurrentMarker) ?? Strings.T("role.current");
            w.IncomingName = Pick(session.Cli.IncomingLabel, git?.IncomingBranch, session.IncomingMarker) ?? Strings.T("role.incoming");
            if (w.CurrentName != w.IncomingName) return;
            w.CurrentName += " (" + Strings.T("role.current") + ")";
            w.IncomingName += " (" + Strings.T("role.incoming") + ")";
        }

        FrameworkElement BuildMergeView()
        {
            fileTitle = Ui.Label(w.FileName, null, 1, true);
            fileTitle.ToolTip = Ui.Tooltip(session.ResultPath);
            operation = Ui.Label("", Ui.Dim);
            previous = new FlatButton("", "\uE70E", ButtonKind.Plain, () => w.Go(-1), null, "prev");
            counter = new FlatButton("", null, ButtonKind.Quiet, () => w.Go(1), null, "counter") { MinWidth = 130 };
            next = new FlatButton("", "\uE70D", ButtonKind.Plain, () => w.Go(1), null, "next");
            easy = new FlatButton("", "\uE8FB", ButtonKind.Tinted, () => w.SolveEasy(), Strings.T("easy.tip") + Keys.Hint(settings, "solve-easy"), "solve-easy") { Margin = new Thickness(10, 0, 0, 0) };
            swap = new FlatButton(Strings.T("swap"), "\uE8AB", ButtonKind.Plain, Swap, Strings.T("swap.tip") + Keys.Hint(settings, "swap-sides"), "swap");
            columnsLayout = new FlatButton("", null, ButtonKind.Plain, () => settings.ResultPosition = "columns", Strings.T("layout.columns.tip") + Keys.Hint(settings, "layout-columns"), "layout-columns") { Picture = (dc, r, c) => DrawLayout(dc, r, c, "columns") };
            bottomLayout = new FlatButton("", null, ButtonKind.Plain, () => settings.ResultPosition = "bottom", Strings.T("layout.bottom.tip") + Keys.Hint(settings, "layout-bottom"), "layout-bottom") { Picture = (dc, r, c) => DrawLayout(dc, r, c, "bottom") };
            view = new FlatButton(Strings.T("view"), null, ButtonKind.Plain, () => ShowViewMenu(view), null, "view") { Chevron = true };
            gear = new FlatButton("", "\uE713", ButtonKind.Plain, ShowSettings, Strings.T("settings") + Keys.Hint(settings, "open-settings"), "settings");

            var left = Ui.Columns("auto *", fileTitle, operation);
            fileTitle.MaxWidth = 420;
            operation.Margin = new Thickness(10, 0, 0, 0);
            var middle = Ui.Row(4, previous, counter, next, easy);
            var right = Ui.Row(6, swap, columnsLayout, bottomLayout, view, gear);
            topGrid = Ui.Columns("* auto *", left, middle, right);
            var top = Ui.Box(topGrid, t => t.Surface, t => t.Border, new Thickness(0, 0, 0, 1), 0, new Thickness(14, 8, 14, 8));
            right.HorizontalAlignment = HorizontalAlignment.Right;
            middle.Margin = new Thickness(12, 0, 12, 0);

            statusDot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center };
            state = Ui.Label("", null, 0, true);
            AutomationProperties.SetAutomationId(state, "state");
            AutomationProperties.SetLiveSetting(state, AutomationLiveSetting.Polite);
            hint = Ui.Label("", Ui.Dim, -1);
            encoding = new FlatButton("", null, ButtonKind.Quiet, ShowEncodings, Strings.T("status.encoding.tip"), "encoding") { Small = true };
            eol = new FlatButton("", null, ButtonKind.Quiet, ShowLineEnds, null, "eol") { Small = true };
            position = new FlatButton("", null, ButtonKind.Quiet, null, null, "position") { Small = true, IsHitTestVisible = false, Focusable = false, MinWidth = 110 };
            cancel = new FlatButton(Strings.T("cancel"), null, ButtonKind.Plain, CancelFile, null, "cancel");
            saveOnly = new FlatButton(Strings.T("save"), null, ButtonKind.Plain, () => Save(false), Strings.T("save") + Keys.Hint(settings, "save"), "save");
            saveClose = new FlatButton(Strings.T("save.close"), null, ButtonKind.Primary, () => Save(true), Strings.T("save.close") + Keys.Hint(settings, "save-close"), "save-close");
            hint.Margin = new Thickness(18, 0, 10, 0);
            var bottom = Ui.Box(Ui.Columns("auto * auto auto", Ui.Row(8, statusDot, state), hint, Ui.Row(0, encoding, eol, position), Ui.Row(8, cancel, saveOnly, saveClose)),
                t => t.Surface, t => t.Border, new Thickness(0, 1, 0, 0), 0, new Thickness(14, 7, 14, 7));

            listConflicts = new FlatButton("", null, ButtonKind.Quiet, () => settings.ListAllChanges = false, null, "list-conflicts") { Small = true };
            listAll = new FlatButton("", null, ButtonKind.Quiet, () => settings.ListAllChanges = true, null, "list-all") { Small = true };
            var tabs = Ui.Box(Ui.Row(4, listConflicts, listAll), t => t.Header, t => t.Border, new Thickness(0, 0, 0, 1), 0, new Thickness(6, 4, 6, 4));
            var list = new DockPanel();
            DockPanel.SetDock(tabs, Dock.Top);
            list.Children.Add(tabs);
            list.Children.Add(new ChangeList(w));
            listHost = Ui.Box(list, t => t.Surface, t => t.Border);

            panesHost = new Border();
            findHost = new Border { Visibility = Visibility.Collapsed };
            var split = new SplitPanel { Minimum = 150 };
            var center = new DockPanel();
            DockPanel.SetDock(findHost, Dock.Top);
            center.Children.Add(findHost);
            center.Children.Add(panesHost);
            split.Children.Add(listHost);
            split.Children.Add(center);
            split.SizeChanged += (s, e) => SizeList(split);
            split.Resized += weights =>
            {
                if (!split.Children.Contains(listHost)) return;
                settings.ListWidth = weights.Length == 0 ? 230 : (int)listHost.ActualWidth;
                SizeList(split);
            };
            listSplit = split;
            split.Margin = new Thickness(8);

            var dock = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            dock.Children.Add(top);
            dock.Children.Add(bottom);
            dock.Children.Add(split);
            dock.SizeChanged += (s, e) => FitBars(e.NewSize.Width);
            return dock;
        }

        SplitPanel listSplit;
        Grid topGrid;
        /// <summary>Set when the person asks for the list in a window too narrow to show it by default.</summary>
        bool listForced;

        void SizeList(SplitPanel split)
        {
            bool wanted = settings.ShowList && (listForced || split.ActualWidth == 0 || split.ActualWidth > 940 * Theme.Current.UiUnit);
            if (wanted != split.Children.Contains(listHost))
            {
                if (wanted) split.Children.Insert(0, listHost); else split.Children.Remove(listHost);
            }
            double width = Math.Min(settings.ListWidth, split.ActualWidth * 0.4);
            split.Weights = wanted && split.ActualWidth > 0 ? new[] { width, Math.Max(1, split.ActualWidth - 6 - width) } : new double[0];
            split.InvalidateMeasure();
        }

        /// <summary>
        /// Drops words before anything gets cut. Works from the measured size of the texts, so it
        /// holds for any font, size and language: first the branch names (the panels show them
        /// too), then the long form of "solve easy ones", then the word on the swap button.
        /// </summary>
        void FitBars(double width)
        {
            const double edges = 28, gaps = 24;
            double title = Math.Min(420, Natural(fileTitle)), names = Math.Min(260, Natural(operation)) + 10;
            double middle = 0, right = 0;
            for (int step = 0; step < 4; step++)
            {
                operation.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
                shortBars = step >= 2;
                easy.Text = Strings.T(shortBars ? "easy.short" : "easy", w.EasyCount);
                swap.Text = step < 3 ? Strings.T("swap") : "";
                if (swap.Text.Length == 0) AutomationProperties.SetName(swap, Strings.T("swap"));
                counter.MinWidth = shortBars ? 0 : 130;
                middle = previous.NaturalWidth + Math.Max(counter.MinWidth, counter.NaturalWidth) + next.NaturalWidth + 8 + (easy.Visibility == Visibility.Visible ? easy.NaturalWidth + 14 : 0);
                right = swap.NaturalWidth + columnsLayout.NaturalWidth + bottomLayout.NaturalWidth + view.NaturalWidth + gear.NaturalWidth + 24;
                if (edges + title + (step == 0 ? names : 0) + gaps + middle + right <= width) break;
            }
            // Centered while there is room on both sides; then the title gives way.
            double side = (width - edges - gaps - middle) / 2;
            bool centered = side >= right && side >= title + (operation.Visibility == Visibility.Visible ? names : 0);
            topGrid.ColumnDefinitions[2].Width = centered ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;

            double buttons = encoding.NaturalWidth + eol.NaturalWidth + cancel.NaturalWidth + saveOnly.NaturalWidth + saveClose.NaturalWidth + 16;
            double left = width - edges - 17 - Natural(state) - buttons;
            double place = Math.Max(position.MinWidth, position.NaturalWidth);
            position.Visibility = left >= place + 10 ? Visibility.Visible : Visibility.Collapsed;
            // An author's line may be cut at the end; the shortcuts only make sense whole.
            double room = left - place - 40;
            hint.Visibility = room >= Natural(hint) || (hint.ToolTip != null && room >= 160) ? Visibility.Visible : Visibility.Hidden;
        }

        /// <summary>Width of a label's whole text, whatever room it has now.</summary>
        double Natural(TextBlock label) => Math.Ceiling(Ui.Text(this, label.Text, label.FontSize, Colors.Black, label.FontWeight == FontWeights.SemiBold).WidthIncludingTrailingWhitespace);

        static void DrawLayout(DrawingContext dc, Rect area, Color color, string layout)
        {
            var pen = Ui.Pen(color, 1.2);
            var fill = Theme.Current.Brush(color);
            var r = new Rect(area.X + 0.5, area.Y + 0.5, area.Width - 1, area.Height - 1);
            if (layout == "columns")
            {
                double third = r.Width / 3;
                dc.DrawRectangle(fill, null, new Rect(r.X + third, r.Y, third, r.Height));
                dc.DrawRoundedRectangle(null, pen, r, 2, 2);
                return;
            }
            double half = Math.Round(r.Height / 2);
            dc.DrawRectangle(fill, null, new Rect(r.X, layout == "bottom" ? r.Y + half : r.Y, r.Width, r.Height - half));
            dc.DrawRoundedRectangle(null, pen, r, 2, 2);
            double y = layout == "bottom" ? r.Y : r.Y + half;
            dc.DrawLine(pen, new Point(r.X + r.Width / 2, y), new Point(r.X + r.Width / 2, y + half));
        }

        // ---- Panels ----

        string LayoutSignature() => string.Join(",", settings.PanelOrder) + settings.ResultPosition + settings.ShowBase;
        string TextSignature() => $"{settings.EditorFont}|{settings.EditorFontSize}|{settings.TabSizeFor(w.FileName)}|{settings.ShowWhitespace}";
        string ThemeSignature() => $"{settings.Theme}|{settings.UiFont}|{settings.UiFontSize}|{string.Join(",", settings.CustomColors.OrderBy(p => p.Key).Select(p => p.Value))}|{TextSignature()}";

        void BuildPanes()
        {
            var focused = panes.FirstOrDefault(p => p.IsKeyboardFocusWithin)?.Role;
            layoutShown = LayoutSignature();
            panes.Clear();
            headers.Clear();
            w.ConfigureGroups();
            var columns = new SplitPanel { Minimum = 140 };
            foreach (var role in w.Main.Roles) columns.Children.Add(BuildPane(role, w.Docked == null || role != Role.Result));
            var main = Ui.Columns("* auto", columns, new OverviewBar(w, w.Main) { Margin = new Thickness(2, HeaderHeight, 0, 0) });
            if (w.Docked == null) panesHost.Child = main;
            else
            {
                var result = Ui.Columns("* auto", BuildPane(Role.Result, false), new OverviewBar(w, w.Docked) { Margin = new Thickness(2, HeaderHeight, 0, 0) });
                bool below = settings.ResultPosition == "bottom";
                var stack = new SplitPanel { Orientation = Orientation.Vertical, Weights = below ? new[] { 1 - settings.ResultRatio, settings.ResultRatio } : new[] { settings.ResultRatio, 1 - settings.ResultRatio } };
                stack.Children.Add(below ? main : result);
                stack.Children.Add(below ? result : main);
                stack.Resized += weights =>
                {
                    settings.ResultRatio = weights.Length == 2 ? weights[below ? 1 : 0] / weights.Sum() : 0.45;
                    if (weights.Length == 0) stack.Weights = below ? new[] { 1 - settings.ResultRatio, settings.ResultRatio } : new[] { settings.ResultRatio, 1 - settings.ResultRatio };
                };
                panesHost.Child = stack;
            }
            w.SetPainter(CreatePainter());
            lastPane = panes.FirstOrDefault(p => p.Role == (focused ?? Role.Result)) ?? panes[0];
            var target = lastPane;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() =>
            {
                if (w == null) return;
                if (focused.HasValue) target.Focus();
                w.Activate(w.ActiveId, true);
            }));
        }

        LinePainter CreatePainter() => new LinePainter(Highlighter.For(w.FileName), settings.TabSizeFor(w.FileName), settings.ShowWhitespace, Ui.Scale(this));

        void RefreshPainter()
        {
            if (w == null) return;
            double row = w.Main.ScrollY / w.Main.RowHeight;
            w.SetPainter(CreatePainter());
            w.Main.ScrollTo(row * w.Main.RowHeight);
            foreach (var pane in panes) pane.InvalidateMeasure();
            UpdateBars();
        }

        protected override void OnDpiChanged(DpiScale old, DpiScale current)
        {
            base.OnDpiChanged(old, current);
            RefreshPainter();
        }

        double HeaderHeight => Math.Round(Theme.Current.UiSize * 2.5);

        FrameworkElement BuildPane(Role role, bool movable)
        {
            var pane = new CodePane(w, role);
            pane.CaretMoved += () =>
            {
                // Windows may hand the focus back to a panel whose file was just closed.
                if (w == null) return;
                if (lastPane != pane && pane.IsKeyboardFocused) lastPane = pane;
                caretMoved |= pane.Caret != default;
                UpdatePosition();
                FitBars(page.ActualWidth);
            };
            pane.HashCopied += () => Flash(Strings.T("copied"));
            panes.Add(pane);
            var header = new PaneHeader(this, role, movable) { Height = HeaderHeight };
            headers[role] = header;
            var dock = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);
            dock.Children.Add(pane);
            return Ui.Box(dock, t => t.Surface, t => role == Role.Current ? Theme.Mix(t.Ours, t.Border, 0.4) : role == Role.Incoming ? Theme.Mix(t.Theirs, t.Border, 0.4) : t.Border);
        }

        void ToggleList() => ShowList(!(settings.ShowList && listSplit.Children.Contains(listHost)));

        void ShowList(bool show)
        {
            listForced = show;
            if (settings.ShowList == show) SizeList(listSplit); else settings.ShowList = show;
        }

        void Swap()
        {
            settings.PanelOrder = settings.PanelOrder.Select(r => r == "current" ? "incoming" : r == "incoming" ? "current" : r).ToArray();
        }

        /// <summary>Puts a panel where another one is, shifting the ones in between.</summary>
        void MovePanel(Role moved, Role target)
        {
            string from = moved.ToString().ToLowerInvariant(), to = target.ToString().ToLowerInvariant();
            var order = settings.PanelOrder.ToList();
            int at = order.IndexOf(to);
            order.Remove(from);
            order.Insert(at, from);
            settings.PanelOrder = order.ToArray();
        }

        /// <summary>Moves a panel past its next visible neighbour.</summary>
        void ShiftPanel(string name, int direction)
        {
            var order = settings.PanelOrder.ToList();
            int at = order.IndexOf(name), other = at + direction;
            while (other >= 0 && other < order.Count && !IsShownInLine(order[other])) other += direction;
            if (other < 0 || other >= order.Count) return;
            order.RemoveAt(at);
            order.Insert(other, name);
            settings.PanelOrder = order.ToArray();
        }

        bool IsShownInLine(string name) => (name != "base" || settings.ShowBase) && (name != "result" || settings.ResultPosition == "columns");

        void OnSettingsChanged()
        {
            if (Strings.Language != settings.Language)
            {
                Strings.Language = settings.Language;
                Rebuild();
                return;
            }
            string theme = w == null ? null : ThemeSignature();
            if (w == null) { Theme.Apply(settings); return; }
            if (theme != themeShown)
            {
                bool bigger = Theme.Current.UiSize != settings.UiFontSize;
                themeShown = theme;
                Theme.Apply(settings);
                RefreshPainter();
                if (bigger) layoutShown = null;
            }
            if (LayoutSignature() != layoutShown) BuildPanes();
            textShown = TextSignature();
            SizeList(listSplit);
            w.ClearHighlights();
            if (!settings.OnlyChanges) w.FoldAll();
            w.Rebuild();
        }

        /// <summary>Recreates the visible texts after a language change, keeping the merge as it is.</summary>
        void Rebuild()
        {
            if (w == null) { if (session == null) ShowHome(null); else if (session.IsDeletion) ShowDeletion(); else ShowBinary(); return; }
            // The find bar is rebuilt with the rest; its highlights must not outlive it.
            w.Search = "";
            SetNames();
            page.Child = BuildMergeView();
            BuildPanes();
            UpdateBars();
        }

        // ---- Bars ----

        void UpdateBars()
        {
            var document = w.Document;
            var theme = Theme.Current;
            int total = document.ConflictCount, left = document.UnresolvedCount, active = w.ActiveConflictNumber, easyCount = w.EasyCount;
            counter.Text = total == 0 ? Strings.T("nav.none") : active > 0 ? Strings.T("nav.conflict", active, total) : total == 1 ? Strings.T("nav.one") : Strings.T("nav.conflicts", total);
            previous.IsEnabled = next.IsEnabled = counter.IsEnabled = total > 0;
            previous.Tip(Strings.T("nav.prev") + Keys.Hint(settings, "prev"));
            next.Tip(Strings.T("nav.next") + Keys.Hint(settings, "next"));
            easy.Visibility = easyCount > 0 && !w.ReadOnly ? Visibility.Visible : Visibility.Collapsed;
            columnsLayout.Active = settings.ResultPosition == "columns";
            bottomLayout.Active = settings.ResultPosition == "bottom";
            listConflicts.Text = $"{Strings.T("list.conflicts")} {total}";
            listAll.Text = $"{Strings.T("list.all")} {document.Segments.Count(s => s.Kind != SegmentKind.Stable)}";
            listConflicts.Active = !settings.ListAllChanges;
            listAll.Active = settings.ListAllChanges;

            string op = git?.Operation;
            operation.Text = Strings.T("op.into", w.IncomingName, w.CurrentName);
            if (op != null) operation.Text = Strings.T("op." + op) + ": " + operation.Text;

            if (flash == null)
            {
                state.Text = w.ReadOnly ? Strings.T("status.readonly") : left == 0 ? Strings.T("status.done") : left == 1 ? Strings.T("status.left1") : Strings.T("status.left", left);
                state.Foreground = theme.Brush(left == 0 ? theme.Ok : theme.Danger);
                statusDot.Background = state.Foreground;
            }
            encoding.Text = EncodingName(session.Format.Encoding);
            bool mixed = session.Format.MixedSources.Count > 0;
            eol.Text = mixed ? Strings.T("status.mixed") : session.Format.Eol.ToString().ToUpperInvariant();
            eol.Tip(Strings.T(mixed ? "status.eol.mixed.tip" : "status.eol.tip"));
            saveOnly.IsEnabled = !w.ReadOnly;
            saveClose.IsEnabled = !w.ReadOnly;
            // Saving is the main thing to do only once nothing is left to decide.
            saveClose.Kind = left == 0 ? ButtonKind.Primary : ButtonKind.Plain;
            saveClose.InvalidateVisual();
            foreach (var header in headers.Values) header.Update();
            UpdatePosition();
            if (page.ActualWidth > 0) FitBars(page.ActualWidth);
        }

        void UpdatePosition()
        {
            if (lastPane == null || position == null) return;
            var caret = lastPane.Caret;
            position.Text = Strings.T("status.pos", caret.Line + 1, caret.Column + 1);
            // Once a line is picked, who wrote it says more than the shortcuts.
            var author = caretMoved ? w.AuthorOf(lastPane.Role, caret.Line) : null;
            string keys = w.Document.ConflictCount == 0 || w.ReadOnly ? "" : Strings.T("status.hint", Keys.Show(Keys.For(settings, "accept-left")), Keys.Show(Keys.For(settings, "accept-right")), Keys.Show(Keys.For(settings, "next")));
            hint.Text = author == null ? keys : Authors.Line(author);
            hint.ToolTip = author == null ? null : Ui.Tooltip(Authors.Details(author));
        }

        /// <summary>Shows a short message in the status bar for a moment.</summary>
        void Flash(string text)
        {
            flash?.Stop();
            state.Text = text;
            state.Foreground = statusDot.Background = Theme.Current.Brush(Theme.Current.Ok);
            flash = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            flash.Tick += (s, e) => { flash.Stop(); flash = null; if (w != null) UpdateBars(); };
            flash.Start();
        }

        static string EncodingName(TextEncoding value)
        {
            switch (value)
            {
                case TextEncoding.Utf8: return "UTF-8";
                case TextEncoding.Utf8Bom: return "UTF-8 BOM";
                case TextEncoding.Utf16Le: return "UTF-16 LE";
                case TextEncoding.Utf16Be: return "UTF-16 BE";
                default: return "Windows-" + TextFile.AnsiEncoding.CodePage;
            }
        }

        void ShowEncodings()
        {
            if (w.ReadOnly) return;
            Ui.Drop(encoding, Ui.Column(0, Enum.GetValues(typeof(TextEncoding)).Cast<TextEncoding>().Select(value => (UIElement)Ui.MenuItem(EncodingName(value), () =>
            {
                formatChanged |= session.Format.Encoding != value;
                session.Format.Encoding = value;
                UpdateBars();
            }, null, session.Format.Encoding == value)).ToArray()));
        }

        void ShowLineEnds()
        {
            if (w.ReadOnly) return;
            bool mixed = session.Format.MixedSources.Count > 0;
            Ui.Drop(eol, Ui.Column(0, new[] { Eol.Lf, Eol.Crlf }.Select(value => (UIElement)Ui.MenuItem(value.ToString().ToUpperInvariant(), () =>
            {
                formatChanged |= mixed || session.Format.Eol != value;
                session.Format.MixedSources.Clear();
                session.Format.Eol = value;
                UpdateBars();
            }, null, !mixed && session.Format.Eol == value)).ToArray()));
        }

        // ---- Commands ----

        Dictionary<string, Action> BuildCommands()
        {
            var side = new Func<bool, Side>(left => left ? w.LeftSide : w.RightSide);
            return new Dictionary<string, Action>
            {
                ["next"] = () => w.Go(1), ["prev"] = () => w.Go(-1), ["first"] = () => w.GoToEnd(false), ["last"] = () => w.GoToEnd(true),
                ["accept-left"] = () => w.UseSide(side(true)), ["accept-right"] = () => w.UseSide(side(false)),
                ["accept-current"] = () => w.UseSide(Side.Current), ["accept-incoming"] = () => w.UseSide(Side.Incoming),
                ["accept-both"] = () => w.Use(Choice.CurrentIncoming), ["accept-both-incoming"] = () => w.Use(Choice.IncomingCurrent),
                ["accept-suggestion"] = () => w.Use(Choice.Combined), ["accept-base"] = () => w.Use(Choice.Base), ["reset"] = () => w.Use(Choice.Unresolved),
                ["solve-easy"] = () => w.SolveEasy(),
                ["accept-all-current"] = () => ConfirmUseAll(Side.Current), ["accept-all-incoming"] = () => ConfirmUseAll(Side.Incoming),
                ["swap-sides"] = Swap, ["layout-columns"] = () => settings.ResultPosition = "columns", ["layout-bottom"] = () => settings.ResultPosition = "bottom",
                ["toggle-base"] = () => settings.ShowBase = !settings.ShowBase, ["toggle-removed"] = () => settings.ShowRemoved = !settings.ShowRemoved,
                ["toggle-list"] = ToggleList, ["toggle-authors"] = () => settings.ShowAuthors = !settings.ShowAuthors, ["toggle-changes-only"] = () => settings.OnlyChanges = !settings.OnlyChanges,
                ["toggle-whitespace"] = () => settings.IgnoreWhitespace = !settings.IgnoreWhitespace, ["toggle-render-whitespace"] = () => settings.ShowWhitespace = !settings.ShowWhitespace,
                ["find"] = ShowFind, ["palette"] = ShowPalette, ["open-settings"] = ShowSettings,
                ["save"] = () => Save(false), ["save-close"] = () => Save(true), ["cancel"] = CancelFile,
            };
        }

        static readonly string[] AlwaysAvailable = { "open-settings", "cancel" };

        public void Run(string command)
        {
            if (w == null && !AlwaysAvailable.Contains(command)) return;
            if (commands.TryGetValue(command, out var action)) action();
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (Shortcut(key, Keyboard.Modifiers)) e.Handled = true;
        }

        public bool Shortcut(Key key, ModifierKeys modifiers)
        {
            if (overlay != null)
            {
                if (key != Key.Escape || capturingKeys) return false;
                CloseOverlay();
                return true;
            }
            if (key == Key.Escape && findHost?.Visibility == Visibility.Visible && w != null) { HideFind(); return true; }
            string command = Keys.CommandFor(settings, Keys.Chord(key, modifiers));
            if (w != null && command == null && (key == Key.F3 || key == Key.F8) && (modifiers & ~ModifierKeys.Shift) == 0)
            {
                int direction = modifiers == ModifierKeys.Shift ? -1 : 1;
                if (key == Key.F3) FindNext(direction); else w.Go(direction);
                return true;
            }
            // Undo belongs to the merge as a whole, so it works from any panel or button.
            if (w != null && command == null && (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) && !(Keyboard.FocusedElement is TextBox) && !(Keyboard.FocusedElement is CodePane pane && pane.Editable))
            {
                if (key == Key.Z && modifiers == ModifierKeys.Control) return w.Document.Undo() || true;
                if (key == Key.Y || key == Key.Z) return w.Document.Redo() || true;
            }
            if (command == null || (w == null && !AlwaysAvailable.Contains(command))) return false;
            Run(command);
            return true;
        }

        // ---- Saving ----

        public void Save(bool close)
        {
            if (w == null || w.ReadOnly) return;
            int left = w.Document.UnresolvedCount, stray = left == 0 ? w.Document.FindStrayMarker(session.OwnMarkers) : -1;
            if (stray >= 0)
            {
                ShowDialog(Strings.T("dlg.stray.title"), Strings.T("dlg.stray.text", stray + 1),
                    new DialogButton(Strings.T("dlg.stray.go"), ButtonKind.Primary, () =>
                    {
                        var pane = panes.First(p => p.Role == Role.Result);
                        pane.Focus();
                        pane.Select(new TextPos(stray, 0), new TextPos(stray, w.Document.Lines[stray].Length));
                    }, "go"),
                    new DialogButton(Strings.T("dlg.open.save"), ButtonKind.Plain, () => Write(false, close), "save-anyway"));
                return;
            }
            if (left == 0) { Write(false, close); return; }
            ShowDialog(left == 1 ? Strings.T("dlg.open.title1") : Strings.T("dlg.open.title", left), Strings.T("dlg.open.text"),
                new DialogButton(Strings.T("dlg.open.go"), ButtonKind.Primary, () => w.Go(1), "go"),
                new DialogButton(Strings.T("dlg.open.save"), ButtonKind.Plain, () => Write(false, close), "save-anyway"));
        }

        void Write(bool overwrite, bool close)
        {
            bool clean = w.Document.UnresolvedCount == 0 && w.Document.FindStrayMarker(session.OwnMarkers) < 0;
            string text = w.Document.Export(session.CurrentMarker ?? session.Cli.CurrentLabel ?? w.CurrentName, session.IncomingMarker ?? session.Cli.IncomingLabel ?? w.IncomingName);
            Store(() => session.Save(text, overwrite, settings.Backup), () => Write(true, close), () => { session.Format.Encoding = TextEncoding.Utf8; Write(overwrite, close); }, () =>
            {
                w.Document.MarkSaved();
                Finish(clean, close);
            });
        }

        /// <summary>Runs a save and turns each way it can fail into a question the person can answer.</summary>
        void Store(Action save, Action overwrite, Action asUtf8, Action done)
        {
            try { save(); }
            catch (ChangedOnDiskException)
            {
                ShowDialog(Strings.T("dlg.changed.title"), Strings.T("dlg.changed.text"),
                    new DialogButton(Strings.T("dlg.keep"), ButtonKind.Plain, null, "keep"), new DialogButton(Strings.T("dlg.changed.yes"), ButtonKind.Danger, overwrite, "overwrite"));
                return;
            }
            catch (UnencodableException e)
            {
                ShowDialog(Strings.T("dlg.encoding.title"), Strings.T("dlg.encoding.text", EncodingName(session.Format.Encoding), e.Characters),
                    new DialogButton(Strings.T("dlg.keep"), ButtonKind.Plain, null, "keep"), new DialogButton(Strings.T("dlg.encoding.yes"), ButtonKind.Primary, asUtf8, "utf8"));
                return;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                ShowDialog(Strings.T("dlg.failed.title"), Strings.T("dlg.failed.text", e.Message), new DialogButton(Strings.T("close"), ButtonKind.Primary, null, "ok"));
                return;
            }
            done();
        }

        void Finish(bool clean, bool close)
        {
            formatChanged = false;
            ExitCode = clean ? 0 : 1;
            if (w != null) Flash(Strings.T(clean ? "status.saved" : "status.saved.open"));
            if (!clean || !session.NeedsGitAdd) { if (close) Leave(); return; }
            string name = Path.GetFileName(session.ResultPath);
            ShowDialog(Strings.T("add.title"), Strings.T("add.text", name),
                new DialogButton(Strings.T("add.no"), ButtonKind.Plain, () => { if (close) Leave(); }, "add-no"),
                new DialogButton(Strings.T("add.yes"), ButtonKind.Primary, () =>
                {
                    if (Git.Add(session.ResultPath)) { session.NeedsGitAdd = false; if (close) Leave(); }
                    else TellGitFailed("add");
                }, "add-yes"));
        }

        /// <summary>Ends this file: back to the list when it was opened from there, otherwise back to git.</summary>
        void Leave()
        {
            if (!openedFromHome) { closeConfirmed = true; Close(); return; }
            CloseFile();
            ShowHome(null);
        }

        /// <summary>Gives up on this file only: a file opened from the start page goes back there.</summary>
        void CancelFile()
        {
            if (!openedFromHome) { Close(); return; }
            if (HasUnsaved) ConfirmDiscard(Leave); else Leave();
        }

        /// <summary>The working file has no markers but is not any known version: probably resolved by hand.</summary>
        void AskAboutFinished() => ShowDialog(Strings.T("finished.title"), Strings.T("finished.text"),
            new DialogButton(Strings.T("finished.restart"), ButtonKind.Plain, null, "restart"),
            new DialogButton(Strings.T("finished.keep"), ButtonKind.Primary, () =>
            {
                if (session.NeedsGitAdd && !Git.Add(session.ResultPath)) { TellGitFailed("add"); return; }
                ExitCode = 0;
                Leave();
            }, "keep-finished"));

        /// <summary>Someone edited the file and left half a conflict block behind.</summary>
        void AskAboutBroken() => ShowDialog(Strings.T("broken.title"), Strings.T("broken.text"),
            new DialogButton(Strings.T("broken.continue"), ButtonKind.Plain, () =>
            {
                bool back = openedFromHome;
                session.ContinueFromFile();
                ShowMerge(session);
                openedFromHome = back;
            }, "continue-broken"),
            new DialogButton(Strings.T("finished.restart"), ButtonKind.Primary, null, "restart"));

        void TellGitFailed(string command) => ShowDialog(Strings.T("git.failed", command, Path.GetFileName(session.ResultPath)), "", new DialogButton(Strings.T("close"), ButtonKind.Primary, null, "ok"));

        void CloseFile()
        {
            flash?.Stop();
            flash = null;
            session = null;
            w = null;
            git = null;
            lastPane = null;
            panes.Clear();
            headers.Clear();
            Title = "conflictz";
        }

        void ConfirmDiscard(Action yes) => ShowDialog(Strings.T("dlg.discard.title"), Strings.T("dlg.discard.text"),
            new DialogButton(Strings.T("dlg.discard.yes"), ButtonKind.Danger, yes, "discard"), new DialogButton(Strings.T("dlg.keep"), ButtonKind.Primary, null, "keep"));

        void ConfirmUseAll(Side side)
        {
            if (w.ReadOnly) return;
            var other = side == Side.Current ? ChangeKind.IncomingOnly : ChangeKind.CurrentOnly;
            var segments = w.Document.Segments;
            string otherName = w.Name(side == Side.Current ? Side.Incoming : Side.Current);
            // Only worth asking when it would undo something git had merged from the other side.
            if (!session.Continues && !segments.Any(s => s.Kind == SegmentKind.Manual || (s.Kind == SegmentKind.Change && (s.Change == other || s.Choice == Choice.Edited)))) { w.UseAll(side, false); return; }
            var buttons = new List<DialogButton> { new DialogButton(Strings.T("cancel"), ButtonKind.Plain, null, "keep") };
            if (w.Document.UnresolvedCount > 0) buttons.Add(new DialogButton(Strings.T("dlg.replaceall.conflicts"), ButtonKind.Primary, () => w.UseAll(side, true), "only-conflicts"));
            buttons.Add(new DialogButton(Strings.T("dlg.replaceall.yes"), w.Document.UnresolvedCount > 0 ? ButtonKind.Plain : ButtonKind.Primary, () => w.UseAll(side, false), "whole-file"));
            ShowDialog(Strings.T("dlg.replaceall.title", w.Name(side)), Strings.T("dlg.replaceall.text", otherName), buttons.ToArray());
        }

        /// <summary>Last resort for a bug: keep the person's work somewhere safe and say where.</summary>
        public string Rescue()
        {
            if (w == null) return null;
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "conflictz-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + w.FileName);
                File.WriteAllText(path, w.Document.Export(w.CurrentName, w.IncomingName));
                return path;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>Title of a panel: which side it is, its branch and commit. Dragging it moves the panel.</summary>
    sealed class PaneHeader : Border
    {
        readonly MainWindow window;
        readonly Role role;
        readonly bool movable;
        readonly TextBlock name;
        readonly FlatButton commit, all, undo, redo;
        Point? pressed;
        PaneHeader over;

        public PaneHeader(MainWindow window, Role role, bool movable)
        {
            this.window = window;
            this.role = role;
            this.movable = movable;
            string key = "role." + role.ToString().ToLowerInvariant();
            var chip = Ui.Label(Strings.T(key), t => Theme.On(Tone(t)), -2, true);
            var badge = Ui.Box(chip, Tone, null, null, 4, new Thickness(7, 1, 7, 2));
            badge.VerticalAlignment = VerticalAlignment.Center;
            name = Ui.Label("", null, 0, true);
            name.Margin = new Thickness(8, 0, 4, 0);
            commit = new FlatButton("", null, ButtonKind.Quiet, CopyHash) { Small = true, Focusable = false };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            if (role == Role.Current || role == Role.Incoming)
            {
                all = new FlatButton(Strings.T("use.all"), null, ButtonKind.Quiet, () => window.Run(role == Role.Current ? "accept-all-current" : "accept-all-incoming"), null, "use-all-" + role.ToString().ToLowerInvariant()) { Small = true };
                actions.Children.Add(all);
            }
            if (role == Role.Result)
            {
                undo = new FlatButton("", "\uE7A7", ButtonKind.Quiet, () => window.Workspace.Document.Undo(), Strings.T("undo") + " (Ctrl+Z)", "undo") { Small = true };
                redo = new FlatButton("", "\uE7A6", ButtonKind.Quiet, () => window.Workspace.Document.Redo(), Strings.T("redo") + " (Ctrl+Y)", "redo") { Small = true };
                actions.Children.Add(undo);
                actions.Children.Add(redo);
            }
            Child = Ui.Columns("auto auto * auto", badge, name, commit, actions);
            commit.HorizontalAlignment = HorizontalAlignment.Left;
            // The name yields to the buttons; the commit only takes what is left after both.
            SizeChanged += (s, e) => name.MaxWidth = Math.Max(24, ActualWidth - badge.ActualWidth - actions.ActualWidth - 30);
            Padding = new Thickness(8, 0, 6, 0);
            BorderThickness = new Thickness(0, 0, 0, 1);
            ToolTip = Ui.Tooltip(Strings.T(key + ".tip") + (movable ? "\n\n" + Strings.T("role.drag") : ""));
            if (movable) Cursor = Cursors.SizeAll;
            Ui.OnTheme(this, t => Paint(false));
            Update();
        }

        Color Tone(Theme t) => role == Role.Current ? t.Ours : role == Role.Incoming ? t.Theirs : role == Role.Result ? t.Accent : t.Dim;

        void Paint(bool target)
        {
            var t = Theme.Current;
            Background = t.Brush(target ? Theme.Mix(t.Accent, t.Header, 0.3) : t.Header);
            BorderBrush = t.Brush(target ? t.Accent : t.Border);
        }

        CommitInfo Info => role == Role.Current ? window.Context?.CurrentCommit : role == Role.Incoming ? window.Context?.IncomingCommit : null;

        public void Update()
        {
            var w = window.Workspace;
            if (w == null) return;
            name.Text = role == Role.Current ? w.CurrentName : role == Role.Incoming ? w.IncomingName : role == Role.Result ? w.FileName : Strings.T(w.Document.Input.HasBase ? "base.common" : "base.none");
            var info = Info;
            commit.Visibility = info == null || info.ShortSha == name.Text ? Visibility.Collapsed : Visibility.Visible;
            if (info != null)
            {
                commit.Text = Strings.T("commit.last", info.ShortSha + "  " + info.Subject);
                commit.Tip(Strings.T("commit.tip", info.Subject, info.Author, info.Date, info.ShortSha, name.Text));
            }
            if (all != null)
            {
                all.IsEnabled = !w.ReadOnly;
                all.Tip(Strings.T("use.all.tip", name.Text));
            }
            if (undo != null)
            {
                undo.IsEnabled = w.Document.CanUndo;
                redo.IsEnabled = w.Document.CanRedo;
            }
        }

        void CopyHash()
        {
            CodePane.SetClipboard(Info.Sha);
            window.Notify(Strings.T("copied"));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!movable) return;
            pressed = e.GetPosition(window);
            CaptureMouse();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (pressed == null) return;
            var at = e.GetPosition(window);
            if (over == null && Math.Abs(at.X - pressed.Value.X) < 8) return;
            var target = window.HeaderAt(at, this);
            if (target == over) return;
            over?.Paint(false);
            over = target;
            over?.Paint(true);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            var target = over;
            ReleaseMouseCapture();
            if (target != null) window.Move(role, target.role);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            over?.Paint(false);
            over = null;
            pressed = null;
        }

        public bool Accepts => movable;
    }

    public sealed partial class MainWindow
    {
        internal GitContext Context => git;
        internal void Notify(string text) => Flash(text);
        internal void Move(Role moved, Role target) => MovePanel(moved, target);

        /// <summary>Header of the panel under the mouse, so a panel can be dropped anywhere over another.</summary>
        internal PaneHeader HeaderAt(Point point, PaneHeader except)
        {
            foreach (var header in headers.Values)
            {
                if (header == except || !header.Accepts || !(header.Parent is FrameworkElement panel)) continue;
                var bounds = panel.TransformToAncestor(this).TransformBounds(new Rect(panel.RenderSize));
                if (point.X >= bounds.Left && point.X <= bounds.Right) return header;
            }
            return null;
        }
    }
}
