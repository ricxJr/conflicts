using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using Conflictz.IO;

namespace Conflictz.Tests
{
    static class GitTests
    {
        /// <summary>A throwaway repository with one conflict waiting to happen between main and feature/x.</summary>
        sealed class Repository : IDisposable
        {
            public readonly string Root = Path.Combine(Path.GetTempPath(), "conflictz-repo-" + Guid.NewGuid().ToString("N"));
            public readonly string Name;
            public string FilePath => Path.Combine(Root, Name);

            public Repository(string name = "file.txt")
            {
                Name = name;
                Directory.CreateDirectory(Root);
                Do("init", "-q", "-b", "main");
                foreach (var pair in new[] { "user.name=Ana", "user.email=a@a", "commit.gpgsign=false", "core.autocrlf=false" }) Do("config", pair.Split('=')[0], pair.Split('=')[1]);
                Commit("base\n", "base");
                Do("checkout", "-q", "-b", "feature/x");
                Commit("feature\n", "from feature");
                Do("checkout", "-q", "main");
                Commit("main\n", "from main");
            }

            public void Do(params string[] args) => Git.RunBytes(Root, out _, args);
            public void Commit(string text, string message) { File.WriteAllText(FilePath, text); Do("add", "-A"); Do("commit", "-q", "-m", message); }

            public void Dispose()
            {
                foreach (string file in Directory.GetFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(Root, true);
            }
        }

        static void Named(Repository repo, string operation, string current, string incoming, string subject)
        {
            var context = Git.Describe(repo.Root);
            Check.Equal(operation, context.Operation, "operation");
            Check.Equal(current, context.CurrentBranch, operation + " destination");
            if (incoming != null) Check.Equal(incoming, context.IncomingBranch, operation + " source");
            Check.Equal(subject, context.IncomingCommit?.Subject, operation + " source commit");
        }

        [Test] static void NamesBothSidesInEveryOperation()
        {
            using (var repo = new Repository())
            {
                repo.Do("merge", "feature/x");
                Named(repo, "merge", "main", "feature/x", "from feature");
                repo.Do("merge", "--abort");
                repo.Do("cherry-pick", "feature/x");
                Named(repo, "cherry-pick", "main", null, "from feature");
                repo.Do("cherry-pick", "--abort");
                repo.Do("checkout", "-q", "feature/x");
                repo.Do("rebase", "main");
                Named(repo, "rebase", "main", "feature/x", "from feature");
                repo.Do("rebase", "--abort");
                repo.Do("checkout", "-q", "--detach", "main");
                repo.Do("merge", "feature/x");
                Check.Equal("feature/x", Git.Describe(repo.Root).IncomingBranch, "detached");
                repo.Do("merge", "--abort");
                repo.Do("worktree", "add", "-q", "tree", "main");
                Git.RunBytes(Path.Combine(repo.Root, "tree"), out _, "merge", "feature/x");
                Check.Equal("main", Git.Describe(Path.Combine(repo.Root, "tree")).CurrentBranch, "worktree");
            }
            // The profile folder may itself be a repository, so git is told not to look above the temporary one.
            string alone = Path.Combine(Path.GetTempPath(), "conflictz-alone-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(alone);
            Environment.SetEnvironmentVariable("GIT_CEILING_DIRECTORIES", Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\').Replace('\\', '/'));
            Check.True(Git.Describe(alone) == null, "outside a repository");
            Environment.SetEnvironmentVariable("GIT_CEILING_DIRECTORIES", null);
            Directory.Delete(alone);
        }

        [Test] static void OpensASingleFileWithTheRealVersions()
        {
            using (var repo = new Repository("ação [1].txt"))
            {
                repo.Do("merge", "feature/x");
                var session = Session.Open(new Cli { Result = repo.FilePath, SingleFile = true });
                Check.Equal("base\n", session.Base.Text);
                Check.Equal("main\n", session.Current.Text);
                Check.Equal("feature\n", session.Incoming.Text);
                Check.True(session.NeedsGitAdd, "git still waits for it");
                Check.Equal(repo.FilePath, Git.ConflictedFiles(repo.Root).Single());
                Check.True(Git.Add(repo.FilePath) && Git.ConflictedFiles(repo.Root).Count == 0, "git add resolves it");
            }
        }

        [Test] static void OpensADeletedVersusChangedFile()
        {
            using (var repo = new Repository())
            {
                repo.Do("rm", "-q", repo.Name);
                repo.Do("commit", "-q", "-m", "gone");
                repo.Do("merge", "feature/x");
                var session = Session.Open(new Cli { Result = repo.FilePath, SingleFile = true });
                Check.True(session.IsDeletion && session.DeletedInCurrent, "asks about the file itself");
                Check.Equal("feature\n", Encoding.UTF8.GetString(session.Survivor));
            }
        }

        [Test] static void ReportsAFileWithoutConflict()
        {
            using (var repo = new Repository())
            {
                try { Session.Open(new Cli { Result = repo.FilePath, SingleFile = true }); }
                catch (NoConflictException) { return; }
                throw new Exception("should say there is nothing to resolve");
            }
        }

        static byte[] Utf8(string text) => new UTF8Encoding(false).GetBytes(text);
        static byte[] Latin(string text) => Encoding.GetEncoding(1252).GetBytes(text);

        /// <summary>Lets git create the conflict, answers it with one side and returns what would be saved.</summary>
        static string Answer(string name, byte[] b, byte[] c, byte[] i, Conflictz.Engine.Choice choice, out Session session)
        {
            using (var repo = new Repository("other.txt"))
            {
                void Commit(byte[] bytes, string message) { File.WriteAllBytes(Path.Combine(repo.Root, name), bytes); repo.Do("add", "-A"); repo.Do("commit", "-q", "-m", message); }
                Commit(b, "b");
                repo.Do("checkout", "-q", "-b", "side"); Commit(i, "i");
                repo.Do("checkout", "-q", "main"); Commit(c, "c");
                repo.Do("merge", "side");
                session = Session.Open(new Cli { Result = Path.Combine(repo.Root, name), SingleFile = true });
                var document = new Conflictz.Engine.MergeDocument(session.Input);
                Check.True(document.UnresolvedCount > 0, name + " has something to decide");
                document.Apply(document.Segments.Where(s => s.IsUnresolved).Select(s => new System.Collections.Generic.KeyValuePair<int, Conflictz.Engine.Choice>(s.Id, choice)).ToList());
                return Encoding.GetEncoding(28591).GetString(session.Format.Encode(document.Export("a", "b")));
            }
        }

        static string Raw(byte[] bytes) => Encoding.GetEncoding(28591).GetString(bytes);

        [Test] static void FreshConflictsWithMixedEncodingsStayIntact()
        {
            string b = "linha um\ndescrição antiga\nfim\n";
            byte[] c = Utf8(b.Replace("antiga", "atual")), i = Latin(b.Replace("antiga", "nova"));
            Check.Equal(Raw(c), Answer("a.mac", Latin(b), c, i, Conflictz.Engine.Choice.Current, out _), "destination converted to UTF-8");
            byte[] mark = { 0xEF, 0xBB, 0xBF };
            c = mark.Concat(Utf8("dois\nx\n")).ToArray();
            Check.Equal(Raw(c), Answer("bom.txt", Utf8("um\nx\n"), c, Utf8("três\nx\n"), Conflictz.Engine.Choice.Current, out _), "one byte order mark, not two");
        }

        [Test] static void FreshConflictsWithMarkerLikeTextStayIntact()
        {
            byte[] c = Utf8("Titulo\n\nHistory\n=======\n- a\n\nfim\n"), i = Utf8("Titulo\n\nCredits\n=======\n- b\n\nfim\n");
            Check.Equal(Raw(c), Answer("README.md", Utf8("Titulo\n\nfim\n"), c, i, Conflictz.Engine.Choice.Current, out _));
            Check.Equal(Raw(i), Answer("README.md", Utf8("Titulo\n\nfim\n"), c, i, Conflictz.Engine.Choice.Incoming, out _));
        }

        [Test] static void FreshConflictsAtTheEndWithoutNewlineStayIntact()
        {
            byte[] b = Utf8("a\nb\nc\nd\nlast"), c = Utf8("a\nb\nc\nd\nlast1"), i = Utf8("A\nb\nc\nd\nlast2");
            Check.Equal("A\nb\nc\nd\nlast1", Answer("end.txt", b, c, i, Conflictz.Engine.Choice.Current, out var session));
            Check.True(!session.Continues, "nobody touched it yet");
            Check.Equal("A\nb\nc\nd\nlast1", Answer("end2.txt", b, c, Utf8("A\nb\nc\nd\nlast2\n"), Conflictz.Engine.Choice.Current, out _), "only the other side ends with a newline");
        }

        [Test] static void OpensConflictsGitCannotMark()
        {
            byte[] Wide(string text) => Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray();
            byte[] c = Wide("a\nção 2\n");
            Check.Equal(Raw(c), Answer("wide.txt", Wide("a\nção 1\n"), c, Wide("a\nção 3\n"), Conflictz.Engine.Choice.Current, out _), "UTF-16");
        }

        [Test] static void NoticesAFileFinishedByHand()
        {
            using (var repo = new Repository())
            {
                repo.Do("merge", "feature/x");
                File.WriteAllText(repo.FilePath, "main and feature, by hand\n");
                Check.True(Session.Open(new Cli { Result = repo.FilePath, SingleFile = true }).LooksFinished, "asks before starting over");
                File.WriteAllText(repo.FilePath, "main\n");
                Check.True(!Session.Open(new Cli { Result = repo.FilePath, SingleFile = true }).LooksFinished, "one of the sides is not a resolution");
            }
        }

        [Test] static void AFileRenamedOnBothSidesIsStillAConflict()
        {
            using (var repo = new Repository("other.txt"))
            {
                string Body(string line) => string.Join("\n", Enumerable.Range(0, 20).Select(n => n == 10 ? line : "line " + n)) + "\n";
                void Put(string name, string text, string message) { File.WriteAllText(Path.Combine(repo.Root, name), text); repo.Do("add", "-A"); repo.Do("commit", "-q", "-m", message); }
                Put("a.txt", Body("base"), "a");
                repo.Do("checkout", "-q", "-b", "side"); repo.Do("mv", "a.txt", "c.txt"); Put("c.txt", Body("theirs"), "c");
                repo.Do("checkout", "-q", "main"); repo.Do("mv", "a.txt", "b.txt"); Put("b.txt", Body("ours"), "b");
                repo.Do("merge", "side");
                var session = Session.Open(new Cli { Result = Path.Combine(repo.Root, "b.txt"), SingleFile = true });
                Check.True(!session.IsDeletion && session.NeedsGitAdd, "nothing was deleted");
                Check.Equal(1, session.Input.Segments.Count(s => s.IsUnresolved));
            }
        }

        [Test] static void HalfABlockIsNeitherFinishedNorUntouched()
        {
            using (var repo = new Repository())
            {
                repo.Do("merge", "feature/x");
                File.WriteAllText(repo.FilePath, "<<<<<<< HEAD\nmain\n=======\nfeature\n");
                var session = Session.Open(new Cli { Result = repo.FilePath, SingleFile = true });
                Check.True(session.LooksBroken && !session.LooksFinished, "says what is wrong");
                Check.Equal(1, session.Input.Segments.Count(s => s.IsUnresolved), "starts from the original versions");
                session.ContinueFromFile();
                Check.True(new Conflictz.Engine.MergeDocument(session.Input).FindStrayMarker(session.OwnMarkers) >= 0, "continuing still warns about the leftover");
            }
        }

        [Test] static void UnderstandsTheMarkerSizeOfTheRepository()
        {
            using (var repo = new Repository())
            {
                File.WriteAllText(Path.Combine(repo.Root, ".git", "info", "attributes"), "*.txt conflict-marker-size=32\n");
                repo.Do("merge", "feature/x");
                Check.True(File.ReadAllText(repo.FilePath).StartsWith(new string('<', 32)), "git used it");
                var session = Session.Open(new Cli { Result = repo.FilePath, SingleFile = true });
                Check.True(!session.LooksFinished && !session.LooksBroken && !session.Continues, "a fresh conflict like any other");
                Check.Equal(32, session.Input.MarkerSize);
            }
        }

        [Test] static void TakingOneSideEverywhereCountsAsFinished()
        {
            string dir = Path.Combine(Path.GetTempPath(), "conflictz-done-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string Put(string name, string text) { string path = Path.Combine(dir, name); File.WriteAllText(path, text); return path; }
            var cli = new Cli { Base = Put("b", "1\na\n2\n3\n4\nb\n5\n"), Current = Put("c", "1\nA\n2\n3\n4\nb\n5\n"), Incoming = Put("i", "1\nX\n2\n3\n4\nB\n5\n"), Result = Put("r", "1\nA\n2\n3\n4\nB\n5\n") };
            Check.True(Session.Open(cli).LooksFinished, "asks instead of opening the conflict again");
            Put("i", "1\na\n2\n3\n4\nB\n5\n");
            Check.True(!Session.Open(cli).LooksFinished, "git merged it alone; there is nothing to ask");
            Directory.Delete(dir, true);
        }

        [Test] static void ContinuesAUtf16FileWithoutBreakingIt()
        {
            string dir = Path.Combine(Path.GetTempPath(), "conflictz-wide-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            byte[] Wide(string text) => Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray();
            string Put(string name, byte[] bytes) { string path = Path.Combine(dir, name); File.WriteAllBytes(path, bytes); return path; }
            const string b = "ção\nx\n1\n2\n3\ny\nfim\n";
            var cli = new Cli { Base = Put("b", Utf8(b)), Current = Put("c", Wide(b.Replace("x", "x1").Replace("y", "y1"))), Incoming = Put("i", Utf8(b.Replace("x", "x2").Replace("y", "y2"))), Result = Put("r", Wide(b.Replace("x", "x1").Replace("y", "y1"))) };
            var first = Session.Open(cli);
            var document = new Conflictz.Engine.MergeDocument(first.Input);
            document.Resolve(document.Segments.First(s => s.IsUnresolved).Id, Conflictz.Engine.Choice.Incoming);
            first.Save(document.Export("a", "b"), false, false);
            var again = Session.Open(cli);
            document = new Conflictz.Engine.MergeDocument(again.Input);
            Check.Equal(1, document.UnresolvedCount, "one was left");
            document.Resolve(document.Segments.First(s => s.IsUnresolved).Id, Conflictz.Engine.Choice.Current);
            Check.Equal(Raw(Wide(b.Replace("x", "x2").Replace("y", "y1"))), Raw(again.Format.Encode(document.Export("a", "b"))));
            Directory.Delete(dir, true);
        }

        [Test] static void DeletionsAreAQuestionAboutTheFile()
        {
            foreach (bool keep in new[] { true, false })
                using (var repo = new Repository())
                {
                    repo.Commit("base\n", "back"); // same text as the ancestor, so git sees the rename
                    repo.Do("mv", repo.Name, "renamed.txt");
                    repo.Do("commit", "-q", "-m", "renamed");
                    repo.Do("checkout", "-q", "feature/x");
                    repo.Do("rm", "-q", repo.Name);
                    repo.Do("commit", "-q", "-m", "gone");
                    repo.Do("checkout", "-q", "main");
                    repo.Do("merge", "feature/x");
                    string path = Git.ConflictedFiles(repo.Root).First();
                    var session = Session.Open(new Cli { Result = path, SingleFile = true });
                    Check.True(session.IsDeletion, "never an empty merge");
                    if (keep) { session.KeepSurvivor(); Check.True(Git.Add(path), "git add"); }
                    else Check.True(Git.Remove(path), "git rm");
                    Check.True(!Git.ConflictedFiles(repo.Root).Contains(path) && File.Exists(path) == keep, keep ? "kept" : "deleted");
                }
        }

        [Test] static void NeverRunsAGitFoundInTheRepository()
        {
            using (var repo = new Repository())
            {
                // Any program will do: this one would answer with something that is not a path.
                File.Copy(Path.Combine(Environment.SystemDirectory, "whoami.exe"), Path.Combine(repo.Root, "git.exe"));
                string before = Environment.CurrentDirectory;
                try
                {
                    Environment.CurrentDirectory = repo.Root;
                    Check.Equal("main", Git.Describe(repo.Root)?.CurrentBranch, "the real git answered");
                }
                finally { Environment.CurrentDirectory = before; }
            }
        }

        /// <summary>Runs against a private git configuration, registry branch and folder.</summary>
        [Test] static void InstallsAndUninstallsWithoutLeavingTraces()
        {
            string sandbox = Path.Combine(Path.GetTempPath(), "conflictz-install-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sandbox);
            string config = Path.Combine(sandbox, "gitconfig");
            File.WriteAllText(config, "[merge]\n\ttool = kdiff3\n[user]\n\tname = Ana\n");
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
            string registry = @"Software\conflictzTests-" + Guid.NewGuid().ToString("N");
            var before = (Integration.RegistryRoot, Integration.InstallDirectory, Integration.ShortcutDirectory);
            using (var former = Registry.CurrentUser.CreateSubKey(registry + @"\Classes\*\shell\MergeScope")) former.SetValue("", "former name");
            try
            {
                Integration.RegistryRoot = registry;
                Integration.InstallDirectory = Path.Combine(sandbox, "with space", "conflictz");
                Integration.ShortcutDirectory = sandbox;
                Integration.Install("Resolver");
                Check.True(Integration.IsInstalled() && Integration.IsGitTool() && Integration.IsInMenu(), "recognises its own installation");
                Check.True(File.Exists(Integration.InstalledExe), "program copied");
                Check.True(File.Exists(Path.Combine(sandbox, "conflictz.lnk")), "shortcut");
                Check.Equal("conflictz", Git.Run(sandbox, "config", "--global", "--get", "merge.tool"));
                string command = Git.Run(sandbox, "config", "--global", "--get", "mergetool.conflictz.cmd");
                Check.True(command.StartsWith("\"" + Integration.InstalledExe.Replace('\\', '/') + "\" --base \"$BASE\"") && command.EndsWith("--result \"$MERGED\""), command);
                using (var former = Registry.CurrentUser.OpenSubKey(registry + @"\Classes\*\shell\MergeScope")) Check.True(former == null, "a single menu entry");
                using (var key = Registry.CurrentUser.OpenSubKey(registry + @"\Classes\*\shell\conflictz\command"))
                    Check.Equal($"\"{Integration.InstalledExe}\" --file \"%1\"", (string)key.GetValue(""));

                Integration.Uninstall();
                Check.Equal("kdiff3", Git.Run(sandbox, "config", "--global", "--get", "merge.tool"), "the previous tool is back");
                Check.True(!File.ReadAllText(config).Contains("conflictz"), "configuration clean");
                Check.True(!File.Exists(Integration.InstalledExe) && !File.Exists(Path.Combine(sandbox, "conflictz.lnk")), "files gone");
                using (var key = Registry.CurrentUser.OpenSubKey(registry + @"\Classes\*\shell\conflictz")) Check.True(key == null, "menu gone");
            }
            finally
            {
                (Integration.RegistryRoot, Integration.InstallDirectory, Integration.ShortcutDirectory) = before;
                Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", null);
                Registry.CurrentUser.DeleteSubKeyTree(registry, false);
                Directory.Delete(sandbox, true);
            }
        }
    }
}
