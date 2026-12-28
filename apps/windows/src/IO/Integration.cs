using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Conflictz.IO
{
    /// <summary>Hooks into git and Explorer. Everything is per user, so no elevation is ever needed.</summary>
    public static class Integration
    {
        /// <summary>Where to write, replaceable so the tests never touch the real machine.</summary>
        public static string RegistryRoot = "Software";
        public static string InstallDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "conflictz");
        public static string ShortcutDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Programs);

        static string MenuKey => RegistryRoot + @"\Classes\*\shell\conflictz";
        static string UninstallKey => RegistryRoot + @"\Microsoft\Windows\CurrentVersion\Uninstall\conflictz";

        static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        public static string InstalledExe => Path.Combine(InstallDirectory, "conflictz.exe");
        public static readonly string RunningExe = Process.GetCurrentProcess().MainModule.FileName;
        public static string Version => typeof(Integration).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";

        public static bool RunsInstalled => string.Equals(RunningExe, InstalledExe, StringComparison.OrdinalIgnoreCase);

        /// <summary>The program git and Explorer should call: the installed copy when there is one.</summary>
        public static string PreferredExe => File.Exists(InstalledExe) ? InstalledExe : RunningExe;

        /// <summary>True when the installed copy is this very build.</summary>
        public static bool IsInstalled()
        {
            try { return RunsInstalled || (File.Exists(InstalledExe) && TextFile.Hash(File.ReadAllBytes(InstalledExe)) == TextFile.Hash(File.ReadAllBytes(RunningExe))); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return false; }
        }

        public const string ProjectPage = "https://github.com/ricxJr/conflicts";

        /// <summary>Hands the project page to the browser. The app itself never touches the network.</summary>
        public static void OpenProjectPage()
        {
            try { Process.Start(new ProcessStartInfo(ProjectPage) { UseShellExecute = true })?.Dispose(); }
            catch (System.ComponentModel.Win32Exception) { }
        }

        // ---- The former name ----

        /// <summary>The app was called MergeScope; this is where that version installs itself.</summary>
        public static string FormerExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MergeScope", "mergescope.exe");
        static string FormerMenuKey => RegistryRoot + @"\Classes\*\shell\MergeScope";
        public static bool HasFormer => File.Exists(FormerExe);

        // ---- git mergetool ----

        static string ToolCommand(string exe) => "\"" + exe.Replace('\\', '/') + "\" --base \"$BASE\" --current \"$LOCAL\" --incoming \"$REMOTE\" --result \"$MERGED\"";

        /// <summary>True when git opens the preferred copy of this program.</summary>
        public static bool IsGitTool()
        {
            string command = Git.Run(Home, "config", "--global", "--get", "mergetool.conflictz.cmd");
            return Git.Run(Home, "config", "--global", "--get", "merge.tool") == "conflictz" && command != null &&
                command.IndexOf(PreferredExe.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static void EnableGitTool(string exe = null)
        {
            string before = Git.Run(Home, "config", "--global", "--get", "merge.tool");
            if (before != null && before != "conflictz") Git.RunBytes(Home, out _, "config", "--global", "mergetool.conflictz.replaced", before);
            foreach (var pair in new[]
            {
                new[] { "merge.tool", "conflictz" },
                new[] { "mergetool.conflictz.cmd", ToolCommand(exe ?? PreferredExe) },
                new[] { "mergetool.conflictz.trustExitCode", "true" },
                new[] { "mergetool.prompt", "false" },
            })
            {
                Git.RunBytes(Home, out int code, "config", "--global", pair[0], pair[1]);
                if (code != 0) throw new IOException("git config --global " + pair[0]);
            }
        }

        /// <summary>Gives merge.tool back to whatever it was before.</summary>
        public static void DisableGitTool()
        {
            if (Git.Run(Home, "config", "--global", "--get", "merge.tool") == "conflictz")
            {
                string before = Git.Run(Home, "config", "--global", "--get", "mergetool.conflictz.replaced");
                // No point in going back to the former version once it is gone.
                if (before == "mergescope" && !HasFormer) before = null;
                if (before != null) Git.RunBytes(Home, out _, "config", "--global", "merge.tool", before);
                else Git.RunBytes(Home, out _, "config", "--global", "--unset", "merge.tool");
            }
            Git.RunBytes(Home, out _, "config", "--global", "--remove-section", "mergetool.conflictz");
        }

        // ---- Explorer menu ----

        public static bool IsInMenu()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(MenuKey + @"\command"))
                return key?.GetValue("") is string command && command.IndexOf(PreferredExe, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static void AddToMenu(string title, string exe = null)
        {
            exe = exe ?? PreferredExe;
            // One entry is enough: this one takes the place of the former name's.
            Registry.CurrentUser.DeleteSubKeyTree(FormerMenuKey, false);
            using (var key = Registry.CurrentUser.CreateSubKey(MenuKey))
            {
                key.SetValue("", title);
                key.SetValue("Icon", exe);
                using (var command = key.CreateSubKey("command")) command.SetValue("", $"\"{exe}\" --file \"%1\"");
            }
        }

        public static void RemoveFromMenu() => Registry.CurrentUser.DeleteSubKeyTree(MenuKey, false);

        // ---- Install ----

        static string Shortcut => Path.Combine(ShortcutDirectory, "conflictz.lnk");

        /// <summary>Copies the program to its fixed place and wires everything to that copy.</summary>
        public static void Install(string menuTitle)
        {
            Directory.CreateDirectory(InstallDirectory);
            if (!RunsInstalled) File.Copy(RunningExe, InstalledExe, true);
            EnableGitTool(InstalledExe);
            AddToMenu(menuTitle, InstalledExe);
            CreateShortcut();
            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", "conflictz");
                key.SetValue("DisplayVersion", Version);
                key.SetValue("DisplayIcon", InstalledExe);
                key.SetValue("Publisher", "conflictz");
                key.SetValue("InstallLocation", InstallDirectory);
                key.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
                key.SetValue("NoModify", 1);
                key.SetValue("NoRepair", 1);
            }
        }

        static void CreateShortcut()
        {
            object shell = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                object link = shell.GetType().InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { Shortcut });
                var type = link.GetType();
                type.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { InstalledExe });
                type.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { "Git merge conflict resolution" });
                type.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
                Marshal.FinalReleaseComObject(link);
            }
            catch (Exception e) when (e is COMException || e is System.Reflection.TargetInvocationException || e is ArgumentNullException) { }
            finally { if (shell != null) Marshal.FinalReleaseComObject(shell); }
        }

        /// <summary>Undoes <see cref="Install"/>. Preferences stay, in case the person comes back.</summary>
        public static void Uninstall()
        {
            DisableGitTool();
            RemoveFromMenu();
            if (File.Exists(Shortcut)) File.Delete(Shortcut);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            // Left behind by this version's startup cache and by the installer of the earlier ones.
            string cache = Path.Combine(InstallDirectory, "cache"), oldUninstaller = Path.Combine(InstallDirectory, "uninstall.exe");
            if (Directory.Exists(cache) && !RunsInstalled) Directory.Delete(cache, true);
            if (File.Exists(oldUninstaller)) File.Delete(oldUninstaller);
            if (!File.Exists(InstalledExe)) return;
            if (!RunsInstalled) { File.Delete(InstalledExe); return; }
            // A running program cannot delete itself, but it can step aside: Windows allows the rename.
            string aside = Path.Combine(Path.GetTempPath(), "conflictz-removed-" + Guid.NewGuid().ToString("N") + ".exe");
            File.Move(InstalledExe, aside);
        }

        // ---- Diagnostics ----

        public static IEnumerable<string> Diagnose()
        {
            string git = Git.Run(Home, "--version");
            yield return "conflictz version: " + Version;
            yield return "Executable: " + RunningExe;
            yield return "Installed: " + (IsInstalled() ? "yes, this version" : File.Exists(InstalledExe) ? "yes, another version" : "no");
            yield return "Git: " + (git ?? "NOT FOUND");
            yield return "Global merge tool: " + (Git.Run(Home, "config", "--global", "--get", "merge.tool") ?? "(not configured)");
            yield return "git mergetool opens it: " + (IsGitTool() ? "yes" : "no");
            yield return "Explorer menu: " + (IsInMenu() ? "yes" : "no");
            yield return "Settings: " + Settings.DefaultPath;
            yield return "Status: " + (git != null ? "ready" : "attention required");
        }
    }
}
