using System;
using System.IO;
using System.Linq;
using System.Text;
using Conflictz.IO;

namespace Conflictz.Tests
{
    static class IoTests
    {
        static byte[] Latin(string text) => Encoding.GetEncoding(1252).GetBytes(text);
        static byte[] RoundTrip(byte[] bytes)
        {
            var file = TextFile.Decode(bytes);
            return OutputFormat.Choose(file, file, file).Encode(file.Text);
        }

        [Test] static void EveryFormatSurvivesARoundTrip()
        {
            var utf8 = new UTF8Encoding(false);
            var samples = new[]
            {
                Latin("; observação\r\n\tset x = 1\r\n"), Latin("ação"), utf8.GetBytes("olá\nção\n"), utf8.GetBytes("x\ny"), new byte[0], utf8.GetBytes("\n"),
                new byte[] { 0xEF, 0xBB, 0xBF }.Concat(utf8.GetBytes("é\r\n")).ToArray(),
                Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("ção\r\n")).ToArray(),
                Encoding.BigEndianUnicode.GetPreamble().Concat(Encoding.BigEndianUnicode.GetBytes("ção\n")).ToArray(),
                utf8.GetBytes("a\r\nb\nc\r\nd\r\n"), utf8.GetBytes("a\nb\r\nc\nd\n"), utf8.GetBytes("stray\rcr\nkept\n"), utf8.GetBytes("old\rmac\r"),
                Enumerable.Range(1, 255).Select(b => (byte)b).ToArray(),
                new byte[] { 0xEF, 0xBB, 0xBF, 0x61, 0xE7, 0xE3, 0x6F, 0x0A },
            };
            for (int i = 0; i < samples.Length; i++)
                Check.Equal(BitConverter.ToString(samples[i]), BitConverter.ToString(RoundTrip(samples[i])), "sample " + i);
        }

        [Test] static void MixedLineEndsStayOnTheirLines()
        {
            var file = TextFile.Decode(Encoding.ASCII.GetBytes("a\r\nb\nc\r\nd\r\n"));
            Check.True(file.MixedCrlf != null, "mixed");
            Check.Equal("a\r\nNEW\r\nb\nc\r\n", Encoding.ASCII.GetString(OutputFormat.Choose(file, file, file).Encode("a\nNEW\nb\nc\n")));
        }

        [Test] static void FormatMergesThreeWay()
        {
            TextFile Of(string text, bool latin = false) => TextFile.Decode(latin ? Latin(text) : new UTF8Encoding(false).GetBytes(text));
            Check.Equal(TextEncoding.Ansi, OutputFormat.Choose(Of("ç\n", true), Of("ç\n", true), Of("ç\n", true)).Encoding);
            Check.Equal(TextEncoding.Utf8, OutputFormat.Choose(Of("ç\n", true), Of("ç\n", true), Of("ç\n")).Encoding, "incoming converted it");
            Check.Equal(TextEncoding.Ansi, OutputFormat.Choose(Of("a\n"), Of("a\n"), Of("ç\n", true)).Encoding, "only incoming has evidence");
            Check.Equal(Eol.Crlf, OutputFormat.Choose(Of("a\n"), Of("a\n"), Of("a\r\n")).Eol);
            Check.Equal(Eol.Lf, OutputFormat.Choose(Of("a\r\n"), Of("a\n"), Of("a\r\n")).Eol);
        }

        [Test] static void RefusesCharactersTheEncodingCannotHold()
        {
            var format = new OutputFormat { Encoding = TextEncoding.Ansi };
            try { format.Encode("ok ção → 😀"); }
            catch (UnencodableException e) { Check.Equal("→ 😀", e.Characters); return; }
            throw new Exception("should have refused");
        }

        [Test] static void DetectsBinary()
        {
            Check.True(TextFile.Decode(new byte[] { 1, 2, 0, 3 }).IsBinary, "NUL means binary");
            Check.True(!TextFile.Decode(Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("a")).ToArray()).IsBinary, "UTF-16 is text");
        }

        [Test] static void JsonRoundTripsAndKeepsUnknownKeys()
        {
            string path = Path.Combine(Path.GetTempPath(), "conflictz-settings-" + Guid.NewGuid().ToString("N"), "settings.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "{\"theme\":\"light\",\"diffSplitRatio\":0.5640096618357487,\"commitDiffWidth\":1799,\"tabSizeOverrides\":{\"mac\":10},\"x\":[1,\"a\\n\\u00e7\",null,true],\"keybindings\":{}}");
            var settings = Settings.Load(path);
            Check.Equal("light", settings.Theme);
            Check.Equal(10, settings.TabSizeFor("SAMPLE.MAC"));
            Check.Equal(4, settings.TabSizeFor("a.cls"));
            settings.ResultPosition = "bottom";
            var again = (System.Collections.Generic.Dictionary<string, object>)Json.Parse(File.ReadAllText(path));
            Check.Equal(0.5640096618357487, (double)again["diffSplitRatio"]);
            Check.Equal("a\nç", (string)((System.Collections.Generic.List<object>)again["x"])[1]);
            Check.Equal("bottom", (string)again["resultPosition"]);
            Directory.Delete(Path.GetDirectoryName(path), true);
        }

        [Test] static void BringsThePreferencesFromTheFormerName()
        {
            string folder = Path.Combine(Path.GetTempPath(), "conflictz-former-" + Guid.NewGuid().ToString("N"));
            string former = Path.Combine(folder, "old.json"), path = Path.Combine(folder, "new", "settings.json");
            Directory.CreateDirectory(folder);
            File.WriteAllText(former, "{\"theme\":\"dark\",\"tabSizeOverrides\":{\"mac\":10}}");
            var settings = Settings.Load(path, former);
            Check.Equal("dark", settings.Theme);
            Check.True(!File.Exists(path), "nothing written just by opening");
            settings.TabSize = 3;
            File.WriteAllText(former, "{\"theme\":\"light\"}");
            settings = Settings.Load(path, former);
            Check.True(settings.Theme == "dark" && settings.TabSize == 3 && settings.TabSizeFor("a.mac") == 10, "carried over, and independent from then on");
            Directory.Delete(folder, true);
        }

        [Test] static void TwoWindowsDoNotUndoEachOthersSettings()
        {
            string path = Path.Combine(Path.GetTempPath(), "conflictz-two-" + Guid.NewGuid().ToString("N") + ".json");
            Settings first = Settings.Load(path), second = Settings.Load(path);
            first.Theme = "dark";
            second.TabSize = 7;
            first.ShowBase = true;
            var now = Settings.Load(path);
            Check.True(now.Theme == "dark" && now.TabSize == 7 && now.ShowBase, "all three survive");
            File.Delete(path);
        }

        [Test] static void NewDefaultsNeverReplaceAChoice()
        {
            var fresh = Settings.InMemory();
            Check.True(fresh.ResultPosition == "bottom" && fresh.ShowWhitespace, "result below, spaces and tabs visible");
            string path = Path.GetTempFileName();
            File.WriteAllText(path, "{\"resultPosition\":\"columns\",\"renderWhitespace\":false}");
            var chosen = Settings.Load(path);
            Check.True(chosen.ResultPosition == "columns" && !chosen.ShowWhitespace, "what the person picked stays");
            File.Delete(path);
        }

        [Test] static void BrokenSettingsFallBackToDefaults()
        {
            string path = Path.GetTempFileName();
            foreach (string text in new[] { "", "{", "[1]", "{\"theme\":5,\"tabSize\":\"x\",\"editorFontSize\":9999}", "nonsense", "{\"a\":\"\\u12\"}", "{\"a\":\"\\" })
            {
                File.WriteAllText(path, text);
                var s = Settings.Load(path);
                Check.True(s.TabSize == 4 && s.EditorFontSize >= 8 && s.EditorFontSize <= 32 && s.Theme == "system", "defaults for " + text);
            }
            File.Delete(path);
        }

        [Test] static void SavingReplacesTheFileAndLeavesNothingBehind()
        {
            string dir = Path.Combine(Path.GetTempPath(), "conflictz é " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "ação.txt");
            File.WriteAllText(path, "old");
            FileWriter.Write(path, Encoding.ASCII.GetBytes("new"), true);
            Check.Equal("new", File.ReadAllText(path));
            Check.Equal("old", File.ReadAllText(path + ".conflictz-backup"));
            Check.Equal(2, Directory.GetFiles(dir).Length);
            Directory.Delete(dir, true);
        }

        [Test] static void CommandLineContract()
        {
            var cli = Cli.Parse(new[] { "--base", "", "--local", "c", "--remote", "i", "--merged", "r", "--wait" });
            Check.True(cli.Base == null && cli.Current == "c" && cli.Incoming == "i" && cli.Result == "r" && !cli.SingleFile, "aliases");
            Check.True(Cli.Parse(new[] { "x.txt" }).SingleFile, "bare path");
            Check.Equal(Command.Welcome, Cli.Parse(new string[0]).Command);
            foreach (string bad in new[] { "--nope", "--current c", "--current", "--file f --current c", "a b" })
            {
                try { Cli.Parse(bad.Split(' ')); }
                catch (ArgumentException) { continue; }
                throw new Exception("should reject: " + bad);
            }
        }

        [Test] static void QuotesArgumentsLikeWindowsExpects()
        {
            Check.Equal("plain", Git.Quote("plain"));
            Check.Equal("\"with space\"", Git.Quote("with space"));
            Check.Equal("\"a\\\"b\"", Git.Quote("a\"b"));
            Check.Equal("\"end \\\\\"", Git.Quote("end \\"));
        }
    }
}
