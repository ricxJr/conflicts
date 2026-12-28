using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Conflictz.IO;

namespace Conflictz.UI
{
    /// <summary>
    /// Shortcuts as text ("Ctrl+Shift+P", "Alt+ArrowDown"): the format of the
    /// settings file since the first version.
    /// </summary>
    public static class Keys
    {
        /// <summary>Every command, in the order the palette and the settings list them.</summary>
        public static readonly string[] Commands =
        {
            "next", "prev", "first", "last", "accept-left", "accept-right", "accept-current", "accept-incoming", "accept-both", "accept-both-incoming",
            "accept-suggestion", "accept-base", "reset", "solve-easy", "accept-all-current", "accept-all-incoming", "swap-sides", "layout-columns", "layout-bottom",
            "toggle-base", "toggle-removed", "toggle-authors", "toggle-list", "toggle-changes-only", "toggle-whitespace", "toggle-render-whitespace", "find", "palette", "open-settings",
            "save", "save-close", "cancel",
        };

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            ["next"] = "Alt+ArrowDown", ["prev"] = "Alt+ArrowUp", ["accept-left"] = "Alt+ArrowLeft", ["accept-right"] = "Alt+ArrowRight",
            ["accept-current"] = "Alt+1", ["accept-incoming"] = "Alt+2", ["accept-both"] = "Alt+3", ["accept-suggestion"] = "Alt+4", ["reset"] = "Alt+0",
            ["solve-easy"] = "Ctrl+E", ["swap-sides"] = "Ctrl+I", ["toggle-authors"] = "Ctrl+B", ["layout-columns"] = "Ctrl+1", ["layout-bottom"] = "Ctrl+2",
            ["find"] = "Ctrl+F", ["palette"] = "Ctrl+Shift+P", ["open-settings"] = "Ctrl+,", ["save"] = "Ctrl+S", ["save-close"] = "Ctrl+Enter", ["cancel"] = "Ctrl+Q",
        };

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint MapVirtualKeyW(uint code, uint type);

        /// <summary>Text form of a key press, or "" while only modifiers are down.</summary>
        public static string Chord(Key key, ModifierKeys modifiers)
        {
            string name = NameOf(key);
            // Alt with the numeric pad is how Windows types characters by code.
            if (name == null || (key >= Key.NumPad0 && key <= Key.NumPad9 && (modifiers & ModifierKeys.Alt) != 0)) return "";
            return ((modifiers & ModifierKeys.Control) != 0 ? "Ctrl+" : "") + ((modifiers & ModifierKeys.Alt) != 0 ? "Alt+" : "") +
                ((modifiers & ModifierKeys.Shift) != 0 ? "Shift+" : "") + ((modifiers & ModifierKeys.Windows) != 0 ? "Meta+" : "") + name;
        }

        static string NameOf(Key key)
        {
            if (key >= Key.A && key <= Key.Z || key >= Key.F1 && key <= Key.F24) return key.ToString();
            if (key >= Key.D0 && key <= Key.D9) return ((int)key - (int)Key.D0).ToString();
            if (key >= Key.NumPad0 && key <= Key.NumPad9) return ((int)key - (int)Key.NumPad0).ToString();
            switch (key)
            {
                case Key.Up: return "ArrowUp";
                case Key.Down: return "ArrowDown";
                case Key.Left: return "ArrowLeft";
                case Key.Right: return "ArrowRight";
                case Key.Escape: return "Escape";
                case Key.Enter: return "Enter";
                case Key.Space: return "Space";
                case Key.Tab: return "Tab";
                case Key.Back: return "Backspace";
                case Key.Delete: return "Delete";
                case Key.Insert: return "Insert";
                case Key.Home: return "Home";
                case Key.End: return "End";
                case Key.PageUp: return "PageUp";
                case Key.PageDown: return "PageDown";
                case Key.LeftCtrl: case Key.RightCtrl: case Key.LeftAlt: case Key.RightAlt: case Key.LeftShift: case Key.RightShift:
                case Key.LWin: case Key.RWin: case Key.System: case Key.None: case Key.ImeProcessed: case Key.DeadCharProcessed: return null;
            }
            uint ch = MapVirtualKeyW((uint)KeyInterop.VirtualKeyFromKey(key), 2) & 0x7FFFFFFF;
            return ch > 32 ? char.ToUpperInvariant((char)ch).ToString() : null;
        }

        /// <summary>Plain letters must keep typing; only chords with Ctrl or Alt, or function keys, can be commands.</summary>
        public static bool CanBind(string chord) => chord.Contains("Ctrl+") || chord.Contains("Alt+") || (chord.Length > 1 && chord.Replace("Shift+", "")[0] == 'F' && chord.Replace("Shift+", "").Length > 1);

        public static string For(Settings settings, string command)
        {
            if (settings.KeyBindings.TryGetValue(command, out string chord)) return chord;
            return Defaults.TryGetValue(command, out chord) ? chord : "";
        }

        /// <summary>Command for a chord. A shortcut the person chose wins over a default one.</summary>
        public static string CommandFor(Settings settings, string chord)
        {
            if (chord.Length == 0) return null;
            var custom = settings.KeyBindings;
            return Commands.FirstOrDefault(c => custom.TryGetValue(c, out string own) && own == chord) ??
                Commands.FirstOrDefault(c => !custom.ContainsKey(c) && Defaults.TryGetValue(c, out string own) && own == chord);
        }

        public static string Show(string chord) => chord.Replace("ArrowDown", "↓").Replace("ArrowUp", "↑").Replace("ArrowLeft", "←").Replace("ArrowRight", "→");

        public static string Hint(Settings settings, string command)
        {
            string chord = For(settings, command);
            return chord.Length == 0 ? "" : " (" + Show(chord) + ")";
        }
    }
}
