using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Conflictz.Engine;

namespace Conflictz.IO
{
    /// <summary>The commit a line comes from.</summary>
    public sealed class LineCommit
    {
        public string Sha, Author, Mail, Committer, Summary;
        public DateTime When;
        public string ShortSha => Sha.Substring(0, Math.Min(8, Sha.Length));
    }

    /// <summary>
    /// Who wrote each line of the two versions, and who removed the ones that are gone.
    /// Always asked about the exact version in conflict: the tip of a branch says who
    /// committed last, which is rarely who wrote the lines being argued about.
    /// </summary>
    public static class Blame
    {
        /// <summary>Long histories take a while; it runs in the background and nothing waits for it.</summary>
        const int Patience = 120000;

        /// <summary>One entry per shown line; null where the line is not in that commit's version.</summary>
        public static LineCommit[] Lines(GitContext git, string revision, string file, IReadOnlyList<string> shown)
        {
            string path = revision == null ? null : PathIn(git, revision, file);
            return path == null ? null : Match(Run(git.Root, "blame", "--porcelain", "--encoding=UTF-8", revision, "--", path), shown);
        }

        /// <summary>
        /// For each line of the common ancestor, the commit that made it disappear on the way
        /// to a side. Null where it is still there, or when it cannot be told.
        /// </summary>
        public static LineCommit[] Removals(GitContext git, string revision, string file, IReadOnlyList<string> baseLines)
        {
            if (revision == null || git.BaseRevision == null) return null;
            string path = PathIn(git, git.BaseRevision, file);
            if (path == null) return null;
            // Walking the history forwards, git names the last commit that still had each line.
            var last = Match(Run(git.Root, "blame", "--reverse", "--porcelain", "--encoding=UTF-8", git.BaseRevision + ".." + revision, "--", path), baseLines);
            if (last == null) return null;
            string tip = Git.Run(git.Root, "rev-parse", revision);
            var next = new Dictionary<string, LineCommit>();
            foreach (string sha in last.Where(c => c != null).Select(c => c.Sha).Distinct())
                next[sha] = sha == tip ? null : FirstChangeAfter(git.Root, sha, revision, path);
            return last.Select(c => c == null ? null : next[c.Sha]).ToArray();
        }

        static LineCommit FirstChangeAfter(string root, string sha, string revision, string path)
        {
            string first = Git.Run(root, "rev-list", "--ancestry-path", "--topo-order", "--reverse", sha + ".." + revision, "--", path)?.Split('\n')[0].Trim();
            if (first == null) return null;
            var parts = Git.Run(root, "show", "-s", "--encoding=UTF-8", "--format=%an%x1f%ae%x1f%cn%x1f%at%x1f%s", first, "--")?.Split('\x1f');
            if (parts == null || parts.Length < 5) return null;
            return new LineCommit { Sha = first, Author = parts[0], Mail = parts[1], Committer = parts[2], When = Date(parts[3]), Summary = parts[4] };
        }

        static byte[] Run(string root, params string[] args)
        {
            var output = Git.RunBytes(root, out int code, Patience, args);
            // People set blame.ignoreRevsFile for every repository, and blame then refuses to work in
            // the ones without that file. The option cannot be undone, only left out.
            if (code != 0) output = Git.RunBytes(root, out code, Patience, args, withoutGlobalConfig: true);
            return code == 0 ? output : null;
        }

        /// <summary>Path of the conflicted file inside a revision, following a rename when it had another name there.</summary>
        static string PathIn(GitContext git, string revision, string file)
        {
            string prefix = Encoding.UTF8.GetString(Git.RunBytes(Path.GetDirectoryName(Path.GetFullPath(file)), out int code, "rev-parse", "--show-prefix")).Trim('\r', '\n');
            if (code != 0) return null;
            string path = prefix + Path.GetFileName(file);
            Git.RunBytes(git.Root, out code, "cat-file", "-e", revision + ":" + path);
            if (code == 0) return path;
            foreach (string known in new[] { git.CurrentRevision, git.IncomingRevision })
            {
                if (known == null || known == revision) continue;
                var changes = Encoding.UTF8.GetString(Git.RunBytes(git.Root, out code, Patience, new[] { "diff", "-M40%", "--diff-filter=R", "--name-status", "-z", revision, known })).Split('\0');
                for (int i = 0; i + 2 < changes.Length; i += 3) if (changes[i + 2] == path) return changes[i + 1];
            }
            return null;
        }

        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        /// <summary>Reads blame's output and lines it up with the text on screen, which may have been edited or re-encoded since.</summary>
        static LineCommit[] Match(byte[] porcelain, IReadOnlyList<string> shown)
        {
            if (porcelain == null) return null;
            var commits = new Dictionary<string, LineCommit>();
            var owners = new List<LineCommit>();
            var content = new StringBuilder();
            LineCommit commit = null;
            // One character per byte keeps the file's own encoding apart from git's UTF-8 headers.
            foreach (string line in Latin1.GetString(porcelain).Split('\n'))
            {
                if (line.StartsWith("\t"))
                {
                    owners.Add(commit);
                    content.Append(line, 1, line.Length - 1).Append('\n');
                    continue;
                }
                int space = line.IndexOf(' ');
                string key = space < 0 ? line : line.Substring(0, space);
                if (key.Length >= 40 && key.All(Uri.IsHexDigit))
                {
                    if (!commits.TryGetValue(key, out commit)) commits[key] = commit = new LineCommit { Sha = key, Author = "", Mail = "", Committer = "", Summary = "" };
                    continue;
                }
                if (commit == null || space < 0) continue;
                string value = Encoding.UTF8.GetString(Latin1.GetBytes(line.Substring(space + 1)));
                switch (key)
                {
                    case "author": commit.Author = value; break;
                    case "author-mail": commit.Mail = value.Trim('<', '>'); break;
                    case "author-time": commit.When = Date(value); break;
                    case "committer": commit.Committer = value; break;
                    case "summary": commit.Summary = value; break;
                }
            }
            var blamed = TextFile.Decode(Latin1.GetBytes(content.ToString())).Text.Split('\n');
            var result = new LineCommit[shown.Count];
            // Text that git counts in other lines (UTF-16) cannot be lined up.
            if (blamed.Length != owners.Count + 1) return null;
            int a = 0, b = 0;
            foreach (var hunk in LineDiff.Compute(blamed, shown.ToArray()).Concat(new[] { new Hunk(blamed.Length, blamed.Length, shown.Count, shown.Count) }))
            {
                for (; a < hunk.AStart; a++, b++) if (a < owners.Count) result[b] = owners[a];
                a = hunk.AEnd;
                b = hunk.BEnd;
            }
            return result;
        }

        static DateTime Date(string seconds) =>
            long.TryParse(seconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? DateTimeOffset.FromUnixTimeSeconds(value).LocalDateTime : default;
    }
}
