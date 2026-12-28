using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Conflictz.UI
{
    public enum Token : byte { Text, Keyword, String, Comment, Number, Meta }

    public struct TokenRun
    {
        public int Start, Length;
        public Token Kind;
    }

    /// <summary>
    /// Small table-driven highlighter. It only needs to make code easy to scan;
    /// an unknown language simply shows as plain text.
    /// </summary>
    public sealed class Highlighter
    {
        string[] lineComments = new string[0];
        string blockOpen, blockClose;
        /// <summary>Quotes that close on the same line, and quotes that may span lines.</summary>
        string quotes = "\"'", longQuotes = "";
        bool doubledQuotes, ignoreCase, markup, wordDashes;
        HashSet<string> keywords = new HashSet<string>();
        /// <summary>Characters that start a "special" word, such as $ or @.</summary>
        string sigils = "";

        static readonly Highlighter Plain = new Highlighter { quotes = "" };

        static HashSet<string> Words(string text, bool ignoreCase = false) =>
            new HashSet<string>(text.Split(' '), ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        const string CWords = "if else for while do switch case default break continue return goto new delete try catch finally throw class struct enum interface extends implements public private protected static final const volatile void int long short char byte float double bool boolean true false null this super import package using namespace typedef sizeof unsigned signed virtual override abstract async await var let function typeof instanceof in of export from as type readonly keyof undefined yield get set";

        static readonly Dictionary<string, Func<Highlighter>> ByExtension = new Dictionary<string, Func<Highlighter>>();

        static void Register(string extensions, Func<Highlighter> create)
        {
            foreach (string extension in extensions.Split(' ')) ByExtension[extension] = create;
        }

        static Highlighter()
        {
            Register("mac int inc cls rtn ro", () => new Highlighter
            {
                lineComments = new[] { "//", ";", "##;", "#;" }, blockOpen = "/*", blockClose = "*/", quotes = "\"", doubledQuotes = true, ignoreCase = true, sigils = "$#^&",
                keywords = Words("set s do d kill k new n quit q if i else e elseif for f while goto g hang h halt job j lock l merge m open o close c read r write w use u xecute x break b tstart ts tcommit tc trollback tro try catch throw return continue zwrite zw class method classmethod property parameter index query trigger storage extends as of include private final abstract not", true),
            });
            Register("ts tsx js jsx mjs cjs java c h cpp hpp cc cs go kt swift php dart scala groovy", () => new Highlighter
            {
                lineComments = new[] { "//" }, blockOpen = "/*", blockClose = "*/", quotes = "\"'", longQuotes = "`", sigils = "@#",
                keywords = Words(CWords + " func fun val defer range map chan string decimal object sealed record internal partial where select out ref params base is echo foreach require include use trait def match when nil iota"),
            });
            Register("rs", () => new Highlighter
            {
                lineComments = new[] { "//" }, blockOpen = "/*", blockClose = "*/", quotes = "\"", sigils = "#",
                keywords = Words("as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait true type unsafe use where while"),
            });
            Register("css scss less", () => new Highlighter { lineComments = new[] { "//" }, blockOpen = "/*", blockClose = "*/", sigils = "@$#.", wordDashes = true });
            Register("py pyw", () => new Highlighter
            {
                lineComments = new[] { "#" }, sigils = "@",
                keywords = Words("and as assert async await break class continue def del elif else except False finally for from global if import in is lambda None nonlocal not or pass raise return self True try while with yield"),
            });
            Register("rb sh bash zsh yml yaml toml ps1 psm1 pl r dockerfile gitignore gitattributes editorconfig", () => new Highlighter
            {
                lineComments = new[] { "#" }, sigils = "$", wordDashes = true, blockOpen = null,
                keywords = Words("if then else elif elseif fi for foreach in do done while case esac function return exit export local end def class module require unless until begin rescue ensure true false null nil yes no param throw try catch", true),
            });
            Register("sql ddl", () => new Highlighter
            {
                lineComments = new[] { "--" }, blockOpen = "/*", blockClose = "*/", doubledQuotes = true, ignoreCase = true,
                keywords = Words("select from where and or not in is null as on join left right inner outer full cross group by order having union all distinct insert into values update set delete create alter drop table view index primary key foreign references default constraint unique check begin end declare if else case when then while return procedure function trigger with exists between like limit top asc desc int integer varchar char date datetime numeric decimal", true),
            });
            Register("json jsonc", () => new Highlighter { lineComments = new[] { "//" }, quotes = "\"", keywords = Words("true false null") });
            Register("xml html htm xhtml svg xaml jrxml csproj props targets config xsl xsd vue wsdl", () => new Highlighter { markup = true, blockOpen = "<!--", blockClose = "-->" });
            Register("ini cfg conf properties env reg", () => new Highlighter { lineComments = new[] { ";", "#" }, quotes = "\"" });
            Register("bat cmd", () => new Highlighter { lineComments = new[] { "::", "rem " }, quotes = "\"", ignoreCase = true, sigils = "%", keywords = Words("echo set if else for in do goto call exit not exist setlocal endlocal defined errorlevel", true) });
        }

        public static Highlighter For(string fileName)
        {
            string name = Path.GetFileName(fileName).ToLowerInvariant();
            string extension = Path.GetExtension(name).TrimStart('.');
            return ByExtension.TryGetValue(extension.Length > 0 ? extension : name, out var create) ? create() : Plain;
        }

        /// <summary>
        /// Splits one line. <paramref name="state"/> carries what is still open from
        /// the previous line (0 nothing, 1 block comment, 2 markup tag, otherwise the
        /// quote character) and the return value is the state for the next one.
        /// </summary>
        public int Scan(string line, int state, List<TokenRun> output)
        {
            int i = 0;
            void Add(int start, int end, Token kind)
            {
                if (end > start && kind != Token.Text) output?.Add(new TokenRun { Start = start, Length = end - start, Kind = kind });
            }

            while (i < line.Length)
            {
                int start = i;
                if (state == 1)
                {
                    int close = line.IndexOf(blockClose, i, StringComparison.Ordinal);
                    i = close < 0 ? line.Length : close + blockClose.Length;
                    Add(start, i, Token.Comment);
                    if (close >= 0) state = 0;
                    continue;
                }
                if (state > 2)
                {
                    i = EndOfString(line, i, (char)state, out bool closed);
                    Add(start, i, Token.String);
                    if (closed) state = 0;
                    continue;
                }
                char ch = line[i];
                if (blockOpen != null && Matches(line, i, blockOpen)) { state = 1; i += blockOpen.Length; Add(start, i, Token.Comment); continue; }
                if (markup) { i = ScanMarkup(line, i, ref state, Add); continue; }
                if (lineComments.Any(c => Matches(line, i, c)) && (ch != '#' || i == 0 || !char.IsLetterOrDigit(line[i - 1])))
                {
                    Add(i, line.Length, Token.Comment);
                    return 0;
                }
                if (longQuotes.IndexOf(ch) >= 0)
                {
                    i = EndOfString(line, i + 1, ch, out bool closed);
                    Add(start, i, Token.String);
                    if (!closed) state = ch;
                    continue;
                }
                if (quotes.IndexOf(ch) >= 0)
                {
                    i = EndOfString(line, i + 1, ch, out _);
                    Add(start, i, Token.String);
                    continue;
                }
                if (char.IsDigit(ch))
                {
                    while (i < line.Length && (char.IsLetterOrDigit(line[i]) || line[i] == '.' || line[i] == '_')) i++;
                    Add(start, i, Token.Number);
                    continue;
                }
                bool sigil = sigils.IndexOf(ch) >= 0;
                if (sigil || IsWordStart(ch))
                {
                    if (sigil) while (i < line.Length && line[i] == ch) i++;
                    while (i < line.Length && IsWord(line[i])) i++;
                    if (i == start) i++;
                    if (sigil) Add(start, i, i > start + 1 ? Token.Meta : Token.Text);
                    else if (keywords.Contains(line.Substring(start, i - start)) && (i >= line.Length || line[i] != '(' || !ignoreCase || i - start > 1)) Add(start, i, Token.Keyword);
                    continue;
                }
                i++;
            }
            return state;
        }

        bool Matches(string line, int at, string text) =>
            string.Compare(line, at, text, 0, text.Length, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) == 0;

        static bool IsWordStart(char ch) => char.IsLetter(ch) || ch == '_' || ch == '%';
        bool IsWord(char ch) => char.IsLetterOrDigit(ch) || ch == '_' || ch == '%' || (wordDashes && ch == '-');

        int EndOfString(string line, int i, char quote, out bool closed)
        {
            for (; i < line.Length; i++)
            {
                if (line[i] == '\\' && !doubledQuotes) { i++; continue; }
                if (line[i] != quote) continue;
                if (doubledQuotes && i + 1 < line.Length && line[i + 1] == quote) { i++; continue; }
                closed = true;
                return i + 1;
            }
            closed = false;
            return line.Length;
        }

        static int ScanMarkup(string line, int i, ref int state, Action<int, int, Token> add)
        {
            int start = i;
            if (state == 0)
            {
                int open = line.IndexOf('<', i);
                if (open < 0) return line.Length;
                if (open > i) return open;
                i++;
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || "/!?:-_.".IndexOf(line[i]) >= 0)) i++;
                add(start, i, Token.Keyword);
                state = 2;
                return i;
            }
            char ch = line[i];
            if (ch == '>') { state = 0; add(i, i + 1, Token.Keyword); return i + 1; }
            if (ch == '"' || ch == '\'')
            {
                int close = line.IndexOf(ch, i + 1);
                i = close < 0 ? line.Length : close + 1;
                add(start, i, Token.String);
                return i;
            }
            if (char.IsLetter(ch))
            {
                while (i < line.Length && (char.IsLetterOrDigit(line[i]) || ":-_.".IndexOf(line[i]) >= 0)) i++;
                add(start, i, Token.Meta);
                return i;
            }
            return i + 1;
        }
    }

    /// <summary>Scan state at the start of each line, computed only as far as the screen needs.</summary>
    public sealed class LineStates
    {
        readonly Highlighter language;
        readonly IReadOnlyList<string> lines;
        readonly List<int> states = new List<int> { 0 };

        public LineStates(Highlighter language, IReadOnlyList<string> lines) { this.language = language; this.lines = lines; }

        public int At(int line)
        {
            while (states.Count <= line && states.Count <= lines.Count) states.Add(language.Scan(lines[states.Count - 1], states[states.Count - 1], null));
            return line < states.Count ? states[line] : 0;
        }

        public void InvalidateFrom(int line)
        {
            int keep = Math.Max(1, line + 1);
            if (states.Count > keep) states.RemoveRange(keep, states.Count - keep);
        }
    }
}
