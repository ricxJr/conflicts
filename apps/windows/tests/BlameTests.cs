using System;
using System.IO;
using System.Linq;
using System.Text;
using Conflictz.Engine;
using Conflictz.IO;
using Conflictz.UI;

namespace Conflictz.Tests
{
    /// <summary>Several people, one file. The tip of each branch is always someone who did not touch the lines in conflict.</summary>
    static class BlameTests
    {
        sealed class Team : IDisposable
        {
            public readonly string Root = Path.Combine(Path.GetTempPath(), "conflictz-team-" + Guid.NewGuid().ToString("N"));
            public readonly string Name;
            readonly Encoding encoding;
            int day;
            public string FilePath => Path.Combine(Root, Name.Replace('/', '\\'));

            public Team(string name = "src/file.txt", Encoding encoding = null)
            {
                Name = name;
                this.encoding = encoding ?? new UTF8Encoding(false);
                Directory.CreateDirectory(Root);
                Do("init", "-q", "-b", "main");
                Do("config", "core.autocrlf", "false");
                Do("config", "commit.gpgsign", "false");
                Do("config", "user.name", "Ninguém"); Do("config", "user.email", "n@n");
            }

            public int Do(params string[] args) { Git.RunBytes(Root, out int code, args); return code; }

            public void Commit(string author, string message, string text, string file = null)
            {
                string path = Path.Combine(Root, (file ?? Name).Replace('/', '\\'));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (text != null) File.WriteAllBytes(path, encoding.GetBytes(text));
                Do("add", "-A");
                Check.Equal(0, Do("-c", "user.name=" + author, "-c", "user.email=" + author.ToLowerInvariant() + "@x", "commit", "-q", "-m", message, "--date=2025-01-" + (++day).ToString("00") + "T12:00:00"), "commit by " + author);
            }

            public void Dispose()
            {
                foreach (string file in Directory.GetFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(Root, true);
            }
        }

        const string Start = "um\ndois\ntrês\nquatro\ncinco\nseis\nsete\noito\n";

        /// <summary>Elisa changed "dois" here and Bruno there; Gabi and Davi committed last, elsewhere.</summary>
        static Team Merging(Encoding encoding = null, string end = "\n")
        {
            var team = new Team(encoding: encoding);
            string T(string text) => text.Replace("\n", end);
            team.Commit("Ana", "cria", T(Start));
            team.Do("checkout", "-q", "-b", "feature");
            team.Commit("Bruno", "Bruno muda dois", T(Start.Replace("dois", "dois do Bruno")));
            team.Commit("Carla", "Carla remove sete", T(Start.Replace("dois", "dois do Bruno").Replace("sete\n", "")));
            team.Commit("Davi", "Davi em outro arquivo", "x", "outro.txt");
            team.Do("checkout", "-q", "main");
            team.Commit("Elisa", "Elisa muda dois", T(Start.Replace("dois", "dois da Elisa")));
            team.Commit("Fábio", "Fábio muda sete", T(Start.Replace("dois", "dois da Elisa").Replace("sete", "sete do Fábio")));
            team.Commit("Gabi", "Gabi em outro arquivo", "y", "mais.txt");
            return team;
        }

        static Workspace Open(Team team, out Session session)
        {
            session = Session.Open(new Cli { Result = team.FilePath, SingleFile = true });
            var git = Git.Describe(Path.GetDirectoryName(team.FilePath));
            var w = new Workspace(Settings.InMemory(), new MergeDocument(session.Input), "file.txt", false);
            w.SetAuthors(Side.Current, Blame.Lines(git, git.CurrentRevision, team.FilePath, session.Input.Current), Blame.Removals(git, git.CurrentRevision, team.FilePath, session.Input.Base));
            w.SetAuthors(Side.Incoming, Blame.Lines(git, git.IncomingRevision, team.FilePath, session.Input.Incoming), Blame.Removals(git, git.IncomingRevision, team.FilePath, session.Input.Base));
            return w;
        }

        static string Who(Workspace w, int conflict, Side side)
        {
            var s = w.Document.Segments.Where(x => x.IsConflict).ElementAt(conflict);
            string names = string.Join(",", w.AuthorsOf(s, side, out bool removed).Select(c => c.Author));
            return removed ? "removed by " + names : names;
        }

        static void SameStory(Workspace w, string context)
        {
            Check.Equal("Elisa", Who(w, 0, Side.Current), context);
            Check.Equal("Bruno", Who(w, 0, Side.Incoming), context);
            Check.Equal("Fábio", Who(w, 1, Side.Current), context);
            Check.Equal("removed by Carla", Who(w, 1, Side.Incoming), context);
            Check.Equal("Ana", w.AuthorOf(Role.Current, 0).Author, context + ": untouched line");
        }

        [Test] static void NamesWhoWroteAndWhoRemovedTheLines()
        {
            using (var team = Merging())
            {
                team.Do("merge", "feature");
                SameStory(Open(team, out _), "merge");
                var git = Git.Describe(team.Root);
                Check.Equal("Gabi Davi", git.CurrentCommit.Author + " " + git.IncomingCommit.Author, "the tips are other people");
            }
        }

        [Test] static void WorksWithAnyEncodingAndLineEnd()
        {
            using (var team = Merging(Encoding.GetEncoding(1252), "\r\n"))
            {
                team.Do("config", "core.autocrlf", "true");
                team.Do("merge", "feature");
                SameStory(Open(team, out _), "windows-1252 with autocrlf");
            }
        }

        [Test] static void FollowsTheResultAndPartlyResolvedFiles()
        {
            using (var team = Merging())
            {
                team.Do("merge", "feature");
                var w = Open(team, out var session);
                int first = w.Document.Segments.First(s => s.IsConflict).Id;
                w.Document.Resolve(first, Choice.IncomingCurrent);
                Check.Equal("Bruno Elisa", w.AuthorOf(Role.Result, 1).Author + " " + w.AuthorOf(Role.Result, 2).Author, "both, in the order taken");
                w.Document.Replace(new TextPos(0, 0), new TextPos(0, 0), "eu ");
                Check.True(w.AuthorOf(Role.Result, 0) == null, "what I typed has no commit");
                session.Save(w.Document.Export("a", "b"), false, false);
                w = Open(team, out session);
                Check.True(session.Continues, "continues from the file");
                Check.Equal("Fábio", Who(w, 0, Side.Current));
                Check.Equal("removed by Carla", Who(w, 0, Side.Incoming));
                Check.True(w.AuthorOf(Role.Current, 0) == null, "typed text is nobody's");
                Check.Equal("Ana", w.AuthorOf(Role.Current, 4).Author, "and the rest still lines up");
            }
        }

        [Test] static void KnowsTheAuthorsInEveryOperation()
        {
            using (var team = Merging())
            {
                team.Do("checkout", "-q", "feature");
                team.Do("rebase", "main");
                var w = Open(team, out _);
                Check.Equal("Elisa", Who(w, 0, Side.Current), "rebase: the branch below");
                Check.Equal("Bruno", Who(w, 0, Side.Incoming), "rebase: my commit");
                team.Do("rebase", "--abort");

                team.Do("checkout", "-q", "main");
                team.Do("cherry-pick", "feature~2");
                w = Open(team, out _);
                Check.Equal("Elisa / Bruno", Who(w, 0, Side.Current) + " / " + Who(w, 0, Side.Incoming), "cherry-pick");
                team.Do("cherry-pick", "--abort");

                team.Do("revert", "--no-edit", "feature~2");
                w = Open(team, out _);
                Check.Equal("Elisa / Ana", Who(w, 0, Side.Current) + " / " + Who(w, 0, Side.Incoming), "revert brings Ana's line back");
                team.Do("revert", "--abort");

                File.WriteAllText(team.FilePath, Start.Replace("dois", "dois guardado"));
                team.Do("stash");
                team.Commit("Hugo", "Hugo muda dois", Start.Replace("dois", "dois do Hugo"));
                team.Do("stash", "pop");
                w = Open(team, out _);
                Check.Equal("Hugo", Who(w, 0, Side.Current), "stash");
                Check.Equal("Ninguém", Who(w, 0, Side.Incoming), "my own stash");
            }
        }

        [Test] static void FollowsARenamedFile()
        {
            using (var team = new Team())
            {
                string body = string.Join("\n", Enumerable.Range(0, 30).Select(i => "linha " + i)) + "\n";
                team.Commit("Ana", "cria", body);
                team.Do("checkout", "-q", "-b", "feature");
                team.Commit("Bruno", "muda", body.Replace("linha 9", "linha do Bruno"));
                team.Do("checkout", "-q", "main");
                team.Commit("Elisa", "muda", body.Replace("linha 9", "linha da Elisa"));
                Directory.CreateDirectory(Path.Combine(team.Root, "novo"));
                team.Do("mv", team.Name, "novo/nome.txt");
                team.Commit("Gabi", "renomeia", null);
                team.Do("merge", "feature");
                string path = Path.Combine(team.Root, "novo", "nome.txt");
                var session = Session.Open(new Cli { Result = path, SingleFile = true });
                var git = Git.Describe(team.Root);
                Check.Equal("Elisa", Blame.Lines(git, git.CurrentRevision, path, session.Input.Current)[9].Author);
                Check.Equal("Bruno", Blame.Lines(git, git.IncomingRevision, path, session.Input.Incoming)[9].Author, "it still has the old name there");
            }
        }

        [Test] static void GivesUpQuietlyWhenGitCannotTell()
        {
            using (var team = Merging())
            {
                team.Do("merge", "feature");
                string config = Path.Combine(team.Root, ".git", "global-for-test");
                File.WriteAllText(config, "[blame]\n\tignoreRevsFile = missing-file\n");
                Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", config);
                try { Check.Equal("Elisa", Who(Open(team, out _), 0, Side.Current), "a broken global setting does not hide the authors"); }
                finally { Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", null); }
                var git = Git.Describe(team.Root);
                Check.True(Blame.Lines(git, git.CurrentRevision, Path.Combine(team.Root, "nao-existe.txt"), new[] { "a" }) == null, "unknown file");
                Check.True(Blame.Lines(git, null, team.FilePath, new[] { "a" }) == null, "unknown side");
            }
        }

        [Test] static void ShowsTheAuthorsOnScreen()
        {
            using (var team = Merging())
            using (var ui = new UiHarness())
            {
                team.Do("merge", "feature");
                ui.Window.OpenFile(team.FilePath);
                var limit = System.Diagnostics.Stopwatch.StartNew();
                while ((!ui.W.HasAuthors || ui.W.AuthorsPending) && limit.ElapsedMilliseconds < 15000) { System.Threading.Thread.Sleep(20); UiHarness.Pump(); }
                SameStory(ui.W, "window");
                Check.Equal("Bruno, " + Authors.Ago(new DateTime(2025, 1, 2)) + " · Bruno muda dois", Authors.Line(ui.W.AuthorOf(Role.Incoming, 1)));
                ui.Snapshot("authors");
                ui.Settings.ShowAuthors = true;
                UiHarness.Pump();
                var pane = ui.Pane(Role.Incoming);
                pane.Select(new TextPos(1, 0), new TextPos(1, 0));
                UiHarness.Pump();
                ui.Snapshot("authors-column");
                ui.Settings.ResultPosition = "bottom";
                UiHarness.Pump();
                ui.Snapshot("authors-bottom");
                ui.Click("cancel");
            }
        }

        [Test] static void SaysHowLongAgoInWords()
        {
            Strings.Language = "pt-br";
            foreach (var pair in new[] { (0, "hoje"), (1, "ontem"), (12, "há 12 dias"), (40, "há um mês"), (200, "há 6 meses"), (400, "há um ano"), (1100, "há 3 anos") })
                Check.Equal(pair.Item2, Authors.Ago(DateTime.Today.AddDays(-pair.Item1)));
        }
    }
}
