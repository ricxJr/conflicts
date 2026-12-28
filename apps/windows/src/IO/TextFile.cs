using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Conflictz.Engine;

namespace Conflictz.IO
{
    public enum TextEncoding { Utf8, Utf8Bom, Utf16Le, Utf16Be, Ansi }
    public enum Eol { Lf, Crlf, Cr }

    /// <summary>Thrown when the text has characters the chosen encoding cannot store.</summary>
    public sealed class UnencodableException : Exception
    {
        public string Characters { get; }
        public UnencodableException(string characters) : base("unencodable: " + characters) { Characters = characters; }
    }

    /// <summary>A file's text plus everything needed to write it back without collateral changes.</summary>
    public sealed class TextFile
    {
        public string Path;
        /// <summary>Text with "\n" line ends.</summary>
        public string Text = "";
        public TextEncoding Encoding;
        /// <summary>Only ASCII bytes and no BOM: says nothing about the encoding.</summary>
        public bool IsAscii = true;
        public Eol Eol;
        public bool HasEol;
        /// <summary>Per line, whether it ended in CRLF. Only set when the file mixes both styles.</summary>
        public bool[] MixedCrlf;
        public bool IsBinary;
        public byte[] Bytes = new byte[0];

        static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        /// <summary>The Windows code page (1252 in Brazil). Files that are not valid UTF-8 are read with it.</summary>
        public static Encoding AnsiEncoding
        {
            get
            {
                var system = System.Text.Encoding.Default;
                return system.IsSingleByte ? system : System.Text.Encoding.GetEncoding(1252);
            }
        }

        public static TextFile Read(string path)
        {
            var file = Decode(File.ReadAllBytes(path));
            file.Path = path;
            return file;
        }

        public static TextFile Decode(byte[] bytes)
        {
            var file = new TextFile { Bytes = bytes };
            string text;
            try
            {
                // Strict everywhere: a byte that does not fit must never turn into a replacement character.
                if (Starts(bytes, 0xFF, 0xFE)) { file.Encoding = TextEncoding.Utf16Le; text = new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2); }
                else if (Starts(bytes, 0xFE, 0xFF)) { file.Encoding = TextEncoding.Utf16Be; text = new UnicodeEncoding(true, false, true).GetString(bytes, 2, bytes.Length - 2); }
                else
                {
                    file.IsBinary = Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, 65536)) >= 0;
                    int skip = Starts(bytes, 0xEF, 0xBB, 0xBF) ? 3 : 0;
                    if (skip > 0) file.Encoding = TextEncoding.Utf8Bom;
                    text = StrictUtf8.GetString(bytes, skip, bytes.Length - skip);
                }
            }
            catch (DecoderFallbackException)
            {
                // Every byte has a character in the Windows code page, so this reading is always reversible.
                file.IsBinary |= file.Encoding == TextEncoding.Utf16Le || file.Encoding == TextEncoding.Utf16Be;
                file.Encoding = TextEncoding.Ansi;
                text = AnsiEncoding.GetString(bytes);
            }
            file.IsAscii = file.Encoding == TextEncoding.Utf8 && bytes.All(b => b < 0x80);
            file.ReadLineEnds(text);
            return file;
        }

        /// <summary>
        /// Text of a file git assembled from versions in different encodings: each line is
        /// read on its own, and a byte order mark pasted into the middle is dropped.
        /// </summary>
        public static string DecodeByLine(byte[] bytes)
        {
            var text = new StringBuilder(bytes.Length);
            for (int start = 0; start < bytes.Length;)
            {
                int end = Array.IndexOf(bytes, (byte)'\n', start);
                end = end < 0 ? bytes.Length : end + 1;
                string line;
                try { line = StrictUtf8.GetString(bytes, start, end - start); }
                catch (DecoderFallbackException) { line = AnsiEncoding.GetString(bytes, start, end - start); }
                text.Append(line.TrimStart('\uFEFF'));
                start = end;
            }
            return text.Replace("\r\n", "\n").ToString();
        }

        static readonly Encoding Latin1 = System.Text.Encoding.GetEncoding(28591);

        /// <summary>Lines as git compares them: one character per byte, only the line end normalized.</summary>
        public static string RawText(byte[] bytes) => Latin1.GetString(bytes).Replace("\r\n", "\n");

        static bool Starts(byte[] bytes, params byte[] prefix) => bytes.Length >= prefix.Length && prefix.SequenceEqual(bytes.Take(prefix.Length));

        void ReadLineEnds(string text)
        {
            var crlf = new List<bool>();
            for (int i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1)) crlf.Add(i > 0 && text[i - 1] == '\r');
            if (crlf.Count == 0)
            {
                // Old Mac files; anything else keeps a stray "\r" as an ordinary character.
                if (text.IndexOf('\r') >= 0) { Eol = Eol.Cr; HasEol = true; text = text.Replace('\r', '\n'); }
                Text = text;
                return;
            }
            HasEol = true;
            int windows = crlf.Count(c => c);
            Eol = windows * 2 >= crlf.Count ? Eol.Crlf : Eol.Lf;
            if (windows > 0 && windows < crlf.Count) MixedCrlf = crlf.ToArray();
            Text = text.Replace("\r\n", "\n");
        }

        public static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes));
        }
    }

    /// <summary>How the result gets written.</summary>
    public sealed class OutputFormat
    {
        public TextEncoding Encoding;
        public Eol Eol;
        /// <summary>Inputs whose mixed line ends are kept line by line; empty for uniform files.</summary>
        public List<TextFile> MixedSources = new List<TextFile>();

        /// <summary>
        /// Merges the format three-way too: if only one side converted the file,
        /// the conversion wins. The conflicted file itself is not trusted because
        /// git pastes bytes of both sides into it.
        /// </summary>
        public static OutputFormat Choose(TextFile b, TextFile current, TextFile incoming)
        {
            var format = new OutputFormat();
            if (current.IsAscii) format.Encoding = incoming.IsAscii ? TextEncoding.Utf8 : incoming.Encoding;
            else if (incoming.IsAscii || b == null || b.IsAscii) format.Encoding = current.Encoding;
            else format.Encoding = current.Encoding == b.Encoding ? incoming.Encoding : current.Encoding;

            if (!current.HasEol) format.Eol = incoming.HasEol ? incoming.Eol : b != null && b.HasEol ? b.Eol : Eol.Lf;
            else if (!incoming.HasEol || b == null || !b.HasEol) format.Eol = current.Eol;
            else format.Eol = current.Eol == b.Eol ? incoming.Eol : current.Eol;

            if (current.MixedCrlf != null) format.MixedSources.Add(current);
            if (format.MixedSources.Count > 0 && incoming.MixedCrlf != null) format.MixedSources.Add(incoming);
            return format;
        }

        public byte[] Encode(string text)
        {
            string output;
            if (MixedSources.Count > 0) output = WithOriginalLineEnds(text);
            else output = Eol == Eol.Lf ? text : text.Replace("\n", Eol == Eol.Crlf ? "\r\n" : "\r");

            switch (Encoding)
            {
                case TextEncoding.Utf8: return new UTF8Encoding(false).GetBytes(output);
                case TextEncoding.Utf8Bom: return new byte[] { 0xEF, 0xBB, 0xBF }.Concat(new UTF8Encoding(false).GetBytes(output)).ToArray();
                case TextEncoding.Utf16Le: return new byte[] { 0xFF, 0xFE }.Concat(System.Text.Encoding.Unicode.GetBytes(output)).ToArray();
                case TextEncoding.Utf16Be: return new byte[] { 0xFE, 0xFF }.Concat(System.Text.Encoding.BigEndianUnicode.GetBytes(output)).ToArray();
                default: return EncodeAnsi(output);
            }
        }

        static byte[] EncodeAnsi(string text)
        {
            var strict = System.Text.Encoding.GetEncoding(TextFile.AnsiEncoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            try { return strict.GetBytes(text); }
            catch (EncoderFallbackException)
            {
                var bad = new List<string>();
                for (int i = 0; i < text.Length && bad.Count < 8; i++)
                {
                    int length = char.IsSurrogatePair(text, i) ? 2 : 1;
                    string ch = text.Substring(i, length);
                    if (text[i] >= 0x80 && !bad.Contains(ch))
                        try { strict.GetBytes(ch); } catch (EncoderFallbackException) { bad.Add(ch); }
                    i += length - 1;
                }
                throw new UnencodableException(string.Join(" ", bad));
            }
        }

        /// <summary>Lines that came from a mixed file keep their own ending; new lines use the dominant one.</summary>
        string WithOriginalLineEnds(string text)
        {
            var lines = text.Split('\n');
            var ends = new bool?[lines.Length];
            foreach (var source in MixedSources)
            {
                var original = source.Text.Split('\n');
                int o = 0, r = 0;
                var hunks = LineDiff.Compute(original, lines);
                hunks.Add(new Hunk(original.Length, original.Length, lines.Length, lines.Length));
                foreach (var hunk in hunks)
                {
                    for (; o < hunk.AStart; o++, r++)
                        if (ends[r] == null && o < source.MixedCrlf.Length) ends[r] = source.MixedCrlf[o];
                    o = hunk.AEnd;
                    r = hunk.BEnd;
                }
            }
            var output = new StringBuilder(text.Length + lines.Length);
            for (int i = 0; i < lines.Length; i++)
            {
                output.Append(lines[i]);
                if (i < lines.Length - 1) output.Append(ends[i] ?? Eol == Eol.Crlf ? "\r\n" : "\n");
            }
            return output.ToString();
        }
    }

    public static class FileWriter
    {
        /// <summary>
        /// Writes next to the target and swaps it in, so a crash or full disk
        /// never leaves half a file. Attributes and permissions stay as they were.
        /// </summary>
        public static void Write(string path, byte[] bytes, bool backup)
        {
            if (backup && File.Exists(path)) File.Copy(path, path + ".conflictz-backup", true);
            if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                File.WriteAllBytes(path, bytes);
                return;
            }
            string directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
            string temp = System.IO.Path.Combine(directory, "." + System.IO.Path.GetFileName(path) + ".conflictz-" + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                try { File.Replace(temp, path, null, true); }
                catch (Exception e) when (e is IOException || e is PlatformNotSupportedException)
                {
                    // Some network shares and scanners refuse the swap; the plain write reports the real problem, if any.
                    File.WriteAllBytes(path, bytes);
                }
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
            }
        }
    }
}
