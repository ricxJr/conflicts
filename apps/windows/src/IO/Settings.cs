using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Conflictz.IO
{
    /// <summary>
    /// Preferences in %APPDATA%\conflictz\settings.json, with the same keys as when the app was
    /// called MergeScope. Keys this version does not know are kept as they are.
    /// </summary>
    public sealed class Settings
    {
        readonly Dictionary<string, object> values;
        readonly string path;

        public event Action Changed;

        Settings(Dictionary<string, object> values, string path) { this.values = values; this.path = path; }

        static string PathOf(string app) => Path.Combine(
            Environment.GetEnvironmentVariable("APPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), app, "settings.json");

        public static string DefaultPath => PathOf("conflictz");
        /// <summary>Where the app kept its preferences under its former name.</summary>
        public static string FormerPath => PathOf("MergeScope");

        /// <summary>
        /// Reads the preferences. While the file does not exist yet, those in
        /// <paramref name="former"/> are used, and carried over with the first change.
        /// </summary>
        public static Settings Load(string path, string former = null) =>
            new Settings(ReadMap(path) ?? (former != null && !File.Exists(path) ? ReadMap(former) : null) ?? new Dictionary<string, object>(), path);

        static Dictionary<string, object> ReadMap(string path)
        {
            try { return File.Exists(path) ? Json.Parse(File.ReadAllText(path)) as Dictionary<string, object> : null; }
            catch (Exception e) when (e is IOException || e is FormatException || e is UnauthorizedAccessException || e is OverflowException) { return null; }
        }

        public static Settings InMemory() => new Settings(new Dictionary<string, object>(), null);

        T Get<T>(string key, T fallback) => values.TryGetValue(key, out var value) && value is T typed ? typed : fallback;

        public void Set(string key, object value)
        {
            if (values.TryGetValue(key, out var old) && Equals(old, value)) return;
            values[key] = value;
            Save(key, value);
            Changed?.Invoke();
        }

        /// <summary>
        /// Writes one preference over whatever the file has now, so windows open at the same
        /// time don't undo each other's changes. Best effort: a read-only profile must never
        /// get in the way of a merge.
        /// </summary>
        void Save(string key, object value)
        {
            if (path == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var stored = ReadMap(path) ?? new Dictionary<string, object>(values);
                stored[key] = value;
                FileWriter.Write(path, new System.Text.UTF8Encoding(false).GetBytes(Json.Write(stored)), false);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        int Number(string key, int fallback, int min, int max)
        {
            double value = Get(key, (double)fallback);
            return double.IsNaN(value) ? fallback : (int)Math.Max(min, Math.Min(max, value));
        }

        double Ratio(string key, double fallback) => Math.Max(0.15, Math.Min(0.85, Get(key, fallback)));

        static string OneOf(string value, params string[] allowed) => allowed.Contains(value) ? value : allowed[0];

        // ---- Appearance ----

        /// <summary>"system", "custom" or the id of a palette. One this version does not have shows as "system" (see Theme.IdOf).</summary>
        public string Theme { get => Get("theme", "system"); set => Set("theme", value); }
        public string Language
        {
            get => OneOf(Get("language", System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt" ? "pt-br" : "en"), "en", "pt-br");
            set => Set("language", value);
        }
        public string UiFont { get => Get("uiFontFamily", ""); set => Set("uiFontFamily", value); }
        public string EditorFont { get => Get("editorFontFamily", ""); set => Set("editorFontFamily", value); }
        public int UiFontSize { get => Number("uiFontSize", 13, 10, 22); set => Set("uiFontSize", (double)value); }
        public int EditorFontSize { get => Number("editorFontSize", 13, 8, 32); set => Set("editorFontSize", (double)value); }

        public Dictionary<string, string> CustomColors => Get<Dictionary<string, object>>("customTheme", null)?
            .Where(p => p.Value is string).ToDictionary(p => p.Key, p => (string)p.Value) ?? new Dictionary<string, string>();

        public void SetCustomColor(string token, string color)
        {
            var map = new Dictionary<string, object>(Get("customTheme", new Dictionary<string, object>()));
            map[token] = color;
            Set("customTheme", map);
        }

        public void ResetCustomColors() => Set("customTheme", new Dictionary<string, object>());

        // ---- Panels ----

        public static readonly string[] Panels = { "current", "base", "result", "incoming" };

        /// <summary>Left-to-right order of the four panels.</summary>
        public string[] PanelOrder
        {
            get
            {
                var stored = Get<List<object>>("panelOrder", null)?.OfType<string>().Where(Panels.Contains).Distinct().ToList();
                return stored != null && stored.Count == Panels.Length ? stored.ToArray() : (string[])Panels.Clone();
            }
            set => Set("panelOrder", value.Cast<object>().ToList());
        }
        /// <summary>"bottom"/"top" give the result the full width; "columns" keeps it among the others.</summary>
        public string ResultPosition { get => OneOf(Get("resultPosition", "bottom"), "bottom", "columns", "top"); set => Set("resultPosition", value); }
        public bool ShowBase { get => Get("showBasePanel", false); set => Set("showBasePanel", value); }
        /// <summary>Show the base lines each side removed, inline and in red.</summary>
        public bool ShowRemoved { get => Get("showRemovedLines", false); set => Set("showRemovedLines", value); }
        /// <summary>Column with the author of each line in the side panels.</summary>
        public bool ShowAuthors { get => Get("showAuthors", false); set => Set("showAuthors", value); }
        public bool ShowList { get => Get("showConflictList", true); set => Set("showConflictList", value); }
        public bool ListAllChanges { get => Get("listAllChanges", false); set => Set("listAllChanges", value); }
        public int ListWidth { get => Number("conflictListWidth", 230, 160, 480); set => Set("conflictListWidth", (double)value); }
        public double ResultRatio { get => Ratio("resultPanelRatio", 0.45); set => Set("resultPanelRatio", value); }

        // ---- Text ----

        public bool OnlyChanges { get => Get("hideUnchangedRegions", false); set => Set("hideUnchangedRegions", value); }
        public bool IgnoreWhitespace { get => Get("ignoreWhitespace", false); set => Set("ignoreWhitespace", value); }
        public bool ShowWhitespace { get => Get("renderWhitespace", true); set => Set("renderWhitespace", value); }
        public int TabSize { get => Number("tabSize", 4, 1, 16); set => Set("tabSize", (double)value); }

        public Dictionary<string, int> TabSizes
        {
            get => Get("tabSizeOverrides", new Dictionary<string, object> { ["mac"] = 10.0, ["cls"] = 10.0 })
                .Where(p => p.Value is double size && size >= 1).ToDictionary(p => p.Key.ToLowerInvariant(), p => (int)Math.Min(16, (double)p.Value));
            set => Set("tabSizeOverrides", value.ToDictionary(p => p.Key, p => (object)(double)p.Value));
        }

        public int TabSizeFor(string fileName)
        {
            string extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
            return TabSizes.TryGetValue(extension, out int size) ? size : TabSize;
        }

        // ---- Behaviour ----

        public bool AutoAdvance { get => Get("autoAdvance", false); set => Set("autoAdvance", value); }
        public bool Backup { get => Get("createBackup", false); set => Set("createBackup", value); }
        public bool HardwareRendering { get => Get("hardwareRendering", false); set => Set("hardwareRendering", value); }
        public string WindowMode { get => OneOf(Get("windowStartMode", "default"), "default", "maximized", "fullscreen"); set => Set("windowStartMode", value); }

        public Dictionary<string, string> KeyBindings => Get<Dictionary<string, object>>("keybindings", null)?
            .Where(p => p.Value is string).ToDictionary(p => p.Key, p => (string)p.Value) ?? new Dictionary<string, string>();

        public void SetKeyBinding(string command, string chord)
        {
            var map = new Dictionary<string, object>(Get("keybindings", new Dictionary<string, object>()));
            if (chord == null) map.Remove(command); else map[command] = chord;
            Set("keybindings", map);
        }

        public void ResetKeyBindings() => Set("keybindings", new Dictionary<string, object>());

        /// <summary>Left, top, width, height, maximized (1/0); null before the first run.</summary>
        public double[] Window
        {
            get
            {
                var stored = Get<List<object>>("window", null)?.OfType<double>().ToArray();
                return stored != null && stored.Length == 5 ? stored : null;
            }
            set => Set("window", value.Cast<object>().ToList());
        }
    }
}
