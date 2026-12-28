using System;
using System.IO;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Conflictz.IO;
using Conflictz.UI;

namespace Conflictz
{
    static class Program
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int process);

        [STAThread]
        static int Main(string[] args)
        {
            // A window program has no console of its own; borrow the caller's so git shows our messages.
            bool console = AttachConsole(-1);
            Cli cli;
            try { cli = Cli.Parse(args); }
            catch (ArgumentException e)
            {
                Complain(e.Message + "\n\nRun 'conflictz --help' for usage.", console);
                return 2;
            }
            var settings = Settings.Load(Settings.DefaultPath, Settings.FormerPath);
            Strings.Language = settings.Language;
            switch (cli.Command)
            {
                case Command.Help: Console.WriteLine(Cli.Usage); return 0;
                case Command.Version: Console.WriteLine("conflictz " + Integration.Version); return 0;
                case Command.Doctor: foreach (string line in Integration.Diagnose()) Console.WriteLine(line); return 0;
                case Command.Install:
                case Command.Uninstall: return Setup(cli.Command == Command.Install, console);
            }

            Session session = null;
            string nothing = null;
            if (cli.Command == Command.Merge)
            {
                try { session = Session.Open(cli); }
                catch (NoConflictException) { nothing = cli.Result; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
                {
                    Complain(e.Message, console);
                    return 3;
                }
            }
            return Run(settings, session, nothing);
        }

        static int Run(Settings settings, Session session, string nothing)
        {
            StartProfile();
            // This is a window of text: drawing it on the CPU is instant and spares ~60 MB of driver.
            if (!settings.HardwareRendering) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var window = new MainWindow(settings, session);
            if (nothing != null) window.TellNoConflict(nothing);
            app.DispatcherUnhandledException += (s, e) =>
            {
                e.Handled = true;
                Log(e.Exception);
                string kept = window.Rescue();
                MessageBox.Show(Strings.T("dlg.crash.text", e.Exception.Message, kept ?? "-"), Strings.T("dlg.crash.title"), MessageBoxButton.OK, MessageBoxImage.Error);
                if (!window.IsVisible) app.Shutdown();
            };
            app.Run(window);
            return window.ExitCode;
        }

        /// <summary>Lets .NET remember which methods startup needs and compile them ahead on another core.</summary>
        static void StartProfile()
        {
            try
            {
                string cache = Path.Combine(Integration.InstallDirectory, "cache");
                Directory.CreateDirectory(cache);
                ProfileOptimization.SetProfileRoot(cache);
                ProfileOptimization.StartProfile("startup-" + Integration.Version);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        static int Setup(bool install, bool console)
        {
            try
            {
                if (install) Integration.Install(Strings.T("menu.entry")); else Integration.Uninstall();
                if (console) Console.WriteLine(install ? "Installed: " + Integration.InstalledExe : "Removed.");
                return 0;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException)
            {
                Complain(e.Message, console);
                return 4;
            }
        }

        /// <summary>Git clients launch us without a console, where a message on stderr would vanish.</summary>
        static void Complain(string message, bool console)
        {
            if (console) Console.Error.WriteLine("conflictz: " + message);
            else MessageBox.Show(message, "conflictz", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        /// <summary>Error type and stack only: never file contents, paths or branch names.</summary>
        static void Log(Exception error)
        {
            try
            {
                string directory = Path.Combine(Integration.InstallDirectory, "logs");
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "conflictz.log"), $"[{DateTime.UtcNow:o}] {Integration.Version} {error.GetType().Name}\n{error.StackTrace}\n");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }
    }
}
