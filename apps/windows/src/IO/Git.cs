using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Conflictz.IO
{
    public sealed class CommitInfo
    {
        public string Sha, ShortSha, Author, Date, Subject;
    }

    /// <summary>Names for the two sides. Everything here is optional: the merge works without it.</summary>
    public sealed class GitContext
    {
        public string Root;
        /// <summary>merge, rebase, cherry-pick, revert or null.</summary>
        public string Operation;
        public string CurrentBranch, IncomingBranch;
        /// <summary>Last commit of each side. Says where the side is, not who wrote its lines (see <see cref="Blame"/>).</summary>
        public CommitInfo CurrentCommit, IncomingCommit;
        /// <summary>Exact versions being merged, and the one both start from.</summary>
        public string CurrentRevision, IncomingRevision, BaseRevision;
    }

    /// <summary>Fixed-argument git calls, without a shell in between.</summary>
    public static class Git
    {
        static readonly Lazy<string> executable = new Lazy<string>(Locate);

        /// <summary>
        /// Full path of git. Windows would otherwise try the working folder first, which is the
        /// repository: a file named git.exe committed there must never run.
        /// </summary>
        static string Locate()
        {
            var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Select(f => f.Trim().Trim('"'))
                .Concat(new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData }.SelectMany(f => new[] { @"Git\cmd", @"Programs\Git\cmd" }.Select(sub => Environment.GetFolderPath(f) + "\\" + sub)));
            foreach (string folder in folders)
            {
                // Only drive or network roots; "." and other relative entries point back into the repository.
                if (folder.Length < 3 || !(folder[1] == ':' && (folder[2] == '\\' || folder[2] == '/') || folder.StartsWith(@"\\")) || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0) continue;
                string candidate = Path.Combine(folder, "git.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        public static byte[] RunBytes(string directory, out int exitCode, params string[] args) => RunBytes(directory, out exitCode, 15000, args);

        public static byte[] RunBytes(string directory, out int exitCode, int patience, string[] args, bool withoutGlobalConfig = false)
        {
            exitCode = -1;
            if (executable.Value == null) return new byte[0];
            try
            {
                var info = new ProcessStartInfo(executable.Value, string.Join(" ", args.Select(Quote)))
                {
                    WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                };
                info.EnvironmentVariables["GIT_OPTIONAL_LOCKS"] = "0";
                if (withoutGlobalConfig) { info.EnvironmentVariables["GIT_CONFIG_GLOBAL"] = "/dev/null"; info.EnvironmentVariables["GIT_CONFIG_NOSYSTEM"] = "1"; }
                using (var process = Process.Start(info))
                {
                    process.StandardInput.Close();
                    var error = process.StandardError.ReadToEndAsync();
                    var output = new MemoryStream();
                    var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
                    if (!process.WaitForExit(patience)) { process.Kill(); return new byte[0]; }
                    Task.WaitAll(copy, error);
                    exitCode = process.ExitCode;
                    return output.ToArray();
                }
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is IOException || e is InvalidOperationException || e is AggregateException)
            {
                return new byte[0];
            }
        }

        /// <summary>Trimmed output, or null when git failed or had nothing to say.</summary>
        public static string Run(string directory, params string[] args)
        {
            string text = Encoding.UTF8.GetString(RunBytes(directory, out int code, args)).Trim();
            return code == 0 && text.Length > 0 ? text : null;
        }

        /// <summary>Quoting rules of CommandLineToArgvW.</summary>
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var text = new StringBuilder("\"");
            int slashes = 0;
            foreach (char ch in arg)
            {
                if (ch == '\\') { slashes++; continue; }
                text.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes).Append(ch);
                slashes = 0;
            }
            return text.Append('\\', slashes * 2).Append('"').ToString();
        }

        static string ReadFile(string directory, string name)
        {
            try
            {
                string text = File.ReadAllText(Path.Combine(directory, name)).Trim();
                return text.Length > 0 ? text : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        public static GitContext Describe(string directory)
        {
            var paths = Run(directory, "rev-parse", "--show-toplevel", "--absolute-git-dir")?.Split('\n');
            if (paths == null || paths.Length < 2) return null;
            var context = new GitContext { Root = paths[0].Trim() };
            string dir = paths[1].Trim();
            string branch = StripHeads(ReadFile(dir, "HEAD"));

            string incoming = null;
            if (Directory.Exists(Path.Combine(dir, "rebase-merge")) || Directory.Exists(Path.Combine(dir, "rebase-apply")))
            {
                // A rebase swaps the roles: "ours" is the branch being rebased onto, "theirs" is your own commit.
                context.Operation = "rebase";
                string state = Directory.Exists(Path.Combine(dir, "rebase-merge")) ? "rebase-merge" : "rebase-apply";
                incoming = ReadFile(dir, "REBASE_HEAD") ?? ReadFile(dir, state + "/original-commit");
                context.IncomingBranch = StripHeads("ref: " + ReadFile(dir, state + "/head-name"));
                string onto = ReadFile(dir, state + "/onto");
                context.CurrentBranch = onto == null ? null : NameOf(directory, onto);
            }
            else if ((incoming = ReadFile(dir, "MERGE_HEAD")) != null)
            {
                context.Operation = "merge";
                incoming = incoming.Split('\n')[0].Trim();
                var named = Regex.Match(ReadFile(dir, "MERGE_MSG") ?? "", @"^Merge (?:remote-tracking )?branch(?:es)? '([^']+)'");
                context.IncomingBranch = named.Success ? named.Groups[1].Value : NameOf(directory, incoming);
            }
            else if ((incoming = ReadFile(dir, "CHERRY_PICK_HEAD")) != null) context.Operation = "cherry-pick";
            else if ((incoming = ReadFile(dir, "REVERT_HEAD")) != null) context.Operation = "revert";
            if (context.CurrentBranch == null) context.CurrentBranch = branch;

            context.CurrentCommit = Commit(directory, "HEAD");
            if (incoming != null) context.IncomingCommit = Commit(directory, incoming);
            context.CurrentRevision = "HEAD";
            switch (context.Operation)
            {
                case "merge":
                    context.IncomingRevision = incoming;
                    context.BaseRevision = Run(directory, "merge-base", "HEAD", incoming);
                    break;
                // One commit is being replayed: what it brings is measured against its parent.
                case "rebase":
                case "cherry-pick":
                    context.IncomingRevision = incoming;
                    context.BaseRevision = incoming == null ? null : incoming + "^";
                    break;
                // Undoing a commit brings back the text from before it.
                case "revert":
                    context.IncomingRevision = incoming + "^";
                    context.BaseRevision = incoming;
                    break;
                default:
                    // "git stash pop" leaves no trace but the stash itself, which stays when it conflicts.
                    if (Run(directory, "ls-files", "-u") != null) context.IncomingRevision = Run(directory, "rev-parse", "--verify", "-q", "refs/stash");
                    if (context.IncomingRevision != null) context.BaseRevision = context.IncomingRevision + "^";
                    break;
            }
            if (context.IncomingBranch == null) context.IncomingBranch = context.IncomingCommit?.ShortSha;
            return context;
        }

        static string StripHeads(string head)
        {
            const string prefix = "ref: refs/heads/";
            return head != null && head.StartsWith(prefix) ? head.Substring(prefix.Length) : null;
        }

        static string NameOf(string directory, string revision)
        {
            string names = Run(directory, "for-each-ref", "--points-at", revision, "--format=%(refname:short)", "refs/heads", "refs/remotes");
            return names?.Split('\n')[0].Trim() ?? Run(directory, "rev-parse", "--short", revision);
        }

        static CommitInfo Commit(string directory, string revision)
        {
            var parts = Run(directory, "show", "-s", "--date=short", "--format=%H%x1f%h%x1f%an%x1f%ad%x1f%s", revision, "--")?.Split('\x1f');
            if (parts == null || parts.Length < 5) return null;
            return new CommitInfo { Sha = parts[0], ShortSha = parts[1], Author = parts[2], Date = parts[3], Subject = parts[4] };
        }

        public sealed class Stages { public byte[] Base, Current, Incoming; }

        /// <summary>The real three versions of a conflicted path, straight from the index. Null when git does not see it as conflicted.</summary>
        public static Stages ReadStages(string file)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(file)), name = Path.GetFileName(file);
            string list = Encoding.UTF8.GetString(RunBytes(directory, out int code, "ls-files", "-u", "-z", "--", ":(literal)" + name));
            if (code != 0 || list.Length == 0) return null;
            var stages = new Stages();
            bool failed = false;
            Parallel.ForEach(list.Split('\0').Where(r => r.Length > 0), record =>
            {
                var fields = record.Split('\t')[0].Split(' ');
                if (fields.Length < 3) return;
                // --filters applies autocrlf and friends, matching what a mergetool launch receives.
                var bytes = RunBytes(directory, out int result, "cat-file", "--filters", "--path=" + name, fields[1]);
                if (result != 0) bytes = RunBytes(directory, out result, "cat-file", "blob", fields[1]);
                if (result != 0) failed = true;
                else if (fields[2] == "1") stages.Base = bytes;
                else if (fields[2] == "2") stages.Current = bytes;
                else stages.Incoming = bytes;
            });
            return failed ? null : stages;
        }

        /// <summary>Full paths of every conflicted file in the repository that contains the directory.</summary>
        public static List<string> ConflictedFiles(string directory)
        {
            string root = Run(directory, "rev-parse", "--show-toplevel");
            if (root == null) return null;
            string list = Encoding.UTF8.GetString(RunBytes(root, out _, "diff", "--name-only", "--diff-filter=U", "-z"));
            return list.Split('\0').Where(n => n.Length > 0).Select(n => Path.GetFullPath(Path.Combine(root, n))).ToList();
        }

        public static bool Add(string file) => OnFile(file, "add");

        /// <summary>Settles a conflict by deleting the file.</summary>
        public static bool Remove(string file) => OnFile(file, "rm", "-q");

        static bool OnFile(string file, params string[] command)
        {
            RunBytes(Path.GetDirectoryName(Path.GetFullPath(file)), out int code, command.Concat(new[] { "--", ":(literal)" + Path.GetFileName(file) }).ToArray());
            return code == 0;
        }
    }
}
