using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Conflictz.Engine;
using Conflictz.IO;
using Conflictz.UI;

namespace Conflictz.Tests
{
    /// <summary>The real window, shown off screen and never activated, so the tests don't disturb whoever is at the machine.</summary>
    sealed class UiHarness : IDisposable
    {
        public const string Base = "import a\n\nfunction total(order) {\n  validate(order);\n  sum(order);\n  save(order);\n}\n\nconst timeout = 3000;\n\nfunction retry(times) {\n  run(times);\n}\n\nfunction audit(order) {\n  log(order);\n}\n";
        public static readonly string Current = Base.Replace("  sum(order);", "  discount(order);\n  sum(order);").Replace("timeout = 3000", "timeout = 5000").Replace("log(order)", "log(order.id)");
        public static readonly string Incoming = Base.Replace("  save(order);", "  credit(order);\n  save(order);").Replace("const timeout", "const requestTimeout").Replace("log(order)", "log(order.user)");

        public readonly string Folder = Path.Combine(Path.GetTempPath(), "conflictz-ui-" + Guid.NewGuid().ToString("N"));
        public readonly MainWindow Window;
        public readonly Settings Settings;
        public Workspace W => Window.Workspace;
        public string ResultPath => Path.Combine(Folder, "result.js");

        public UiHarness(string b = Base, string current = null, string incoming = null, string name = "result.js", Action<Settings> setup = null, Encoding encoding = null, double width = 1400, double height = 860, bool readOnly = false, string disk = null)
        {
            Ui.MenusStayOpen = true;
            Directory.CreateDirectory(Folder);
            encoding = encoding ?? new UTF8Encoding(false);
            string Put(string file, string text) { string path = Path.Combine(Folder, file); File.WriteAllBytes(path, encoding.GetBytes(text)); return path; }
            var cli = new Cli { Current = Put("local", current ?? Current), Incoming = Put("remote", incoming ?? Incoming), CurrentLabel = "main", IncomingLabel = "feature/credit", ReadOnly = readOnly };
            if (b != null) cli.Base = Put("base", b);
            cli.Result = Path.Combine(Folder, name);
            if (!File.Exists(cli.Result)) File.WriteAllBytes(cli.Result, encoding.GetBytes(disk ?? current ?? Current));
            Settings = Settings.InMemory();
            Settings.Language = "pt-br";
            Settings.Theme = "light";
            // Most tests talk about three panels in line; the ones about the default layout ask for it.
            Settings.ResultPosition = "columns";
            setup?.Invoke(Settings);
            Window = new MainWindow(Settings, Session.Open(cli)) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, WindowState = WindowState.Normal, Left = -20000, Top = 0, Width = width, Height = height };
            Window.SourceInitialized += (s, e) => ((HwndSource)PresentationSource.FromVisual(Window)).AddHook(AllowAnySize);
            Window.Show();
            // The window was created before the hook existed, so it may have been capped: ask again.
            Window.Width = width - 1; Window.Height = height - 1;
            Window.Width = width; Window.Height = height;
            Pump();
            Check.True(Math.Abs(Window.ActualWidth - width) < 2, $"the test window should be {width} wide, not {Window.ActualWidth}");
        }

        /// <summary>Windows caps a window at the size of the screen, and build servers have small ones.</summary>
        static IntPtr AllowAnySize(IntPtr window, int message, IntPtr w, IntPtr limits, ref bool handled)
        {
            const int GetMinMaxInfo = 0x24, MaxTrackWidth = 32, MaxTrackHeight = 36;
            if (message != GetMinMaxInfo) return IntPtr.Zero;
            Marshal.WriteInt32(limits, MaxTrackWidth, 10000);
            Marshal.WriteInt32(limits, MaxTrackHeight, 10000);
            // Not marked as handled: WPF comes next and has to read these limits too.
            return IntPtr.Zero;
        }

        public static void Pump()
        {
            for (int i = 0; i < 3; i++) Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        public static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var below in All<T>(child)) yield return below;
            }
        }

        public CodePane Pane(Role role) => All<CodePane>(Window).Single(p => p.Role == role);
        public IEnumerable<CodePane> Panes => All<CodePane>(Window).OrderBy(p => X(p));
        public double X(Visual visual) => visual.TransformToAncestor(Window).Transform(new Point()).X;
        public double Y(Visual visual) => visual.TransformToAncestor(Window).Transform(new Point()).Y;
        public FlatButton Button(string id) => All<FlatButton>(Window).FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == id && b.IsVisible);

        public void Click(string id)
        {
            var button = Button(id) ?? throw new Exception("no visible button " + id);
            Check.True(button.IsEnabled, id + " is disabled");
            Click(button);
        }

        public static void Click(ButtonBase button)
        {
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
            Pump();
        }

        public void Key(Key key, ModifierKeys modifiers = ModifierKeys.None)
        {
            if (!Window.Shortcut(key, modifiers)) Pane(Role.Result).Press(key, modifiers);
            Pump();
        }

        public void Snapshot(string name)
        {
            string folder = Environment.GetEnvironmentVariable("CONFLICTZ_SHOTS");
            if (string.IsNullOrEmpty(folder)) return;
            Pump();
            var content = (FrameworkElement)Window.Content;
            var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle(Window.Background, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            bitmap.Render(back);
            bitmap.Render(content);
            Save(bitmap, Path.Combine(folder, name + ".png"));
        }

        public void SnapshotMenu(string name)
        {
            string folder = Environment.GetEnvironmentVariable("CONFLICTZ_SHOTS");
            if (string.IsNullOrEmpty(folder)) return;
            Pump();
            var menu = Ui.MenuContent;
            var bitmap = new RenderTargetBitmap((int)menu.ActualWidth, (int)menu.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(menu);
            Save(bitmap, Path.Combine(folder, name + ".png"));
        }

        public static void Save(BitmapSource bitmap, string path)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(path)) encoder.Save(file);
        }

        public void Dispose()
        {
            if (Window.IsVisible)
            {
                Window.CloseOverlay();
                while (W != null && W.Document.CanUndo) W.Document.Undo();
                Window.Close();
                if (Window.IsVisible && Window.HasOverlay) Click("dialog-discard");
            }
            Pump();
            try { Directory.Delete(Folder, true); } catch (IOException) { }
        }
    }
}
