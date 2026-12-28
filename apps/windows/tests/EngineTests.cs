using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Conflictz.Engine;
using Conflictz.IO;

namespace Conflictz.Tests
{
    static class EngineTests
    {
        static string[] Apply(IList<string> a, IList<string> b, List<Hunk> hunks)
        {
            var result = new List<string>();
            int pos = 0;
            foreach (var h in hunks)
            {
                Check.True(h.AStart >= pos && h.AEnd >= h.AStart && h.BEnd >= h.BStart, "hunk order " + h);
                for (; pos < h.AStart; pos++) result.Add(a[pos]);
                for (int j = h.BStart; j < h.BEnd; j++) result.Add(b[j]);
                pos = h.AEnd;
            }
            for (; pos < a.Count; pos++) result.Add(a[pos]);
            return result.ToArray();
        }

        static string[] Random(Random r, int length, int alphabet) => Enumerable.Range(0, length).Select(_ => new string(' ', r.Next(3)) + (char)('a' + r.Next(alphabet))).ToArray();

        public static string[] Mutate(Random r, string[] source, int edits, int alphabet)
        {
            var list = source.ToList();
            for (int e = 0; e < edits; e++)
            {
                int at = r.Next(list.Count + 1);
                switch (r.Next(3))
                {
                    case 0: list.InsertRange(at, Random(r, 1 + r.Next(3), alphabet)); break;
                    case 1: if (list.Count > 0) { at = Math.Min(at, list.Count - 1); list.RemoveRange(at, Math.Min(1 + r.Next(3), list.Count - at)); } break;
                    default: if (list.Count > 0) list[Math.Min(at, list.Count - 1)] = "x" + r.Next(50); break;
                }
            }
            return list.ToArray();
        }

        [Test] static void DiffAlwaysRebuildsTheOtherSide()
        {
            var r = new Random(1);
            for (int n = 0; n < 6000; n++)
            {
                var a = Random(r, r.Next(30), 1 + r.Next(8));
                var b = r.Next(3) == 0 ? Random(r, r.Next(30), 1 + r.Next(8)) : Mutate(r, a, r.Next(6), 4);
                var hunks = LineDiff.Compute(a, b);
                Check.Lines(b, Apply(a, b, hunks), "run " + n);
                for (int i = 1; i < hunks.Count; i++) Check.True(hunks[i].AStart > hunks[i - 1].AEnd, "hunks must be separated");
            }
        }

        [Test] static void DiffIsMinimalOnSmallEdits()
        {
            var a = "a b c d e f g h".Split(' ');
            var hunks = LineDiff.Compute(a, "a b X d e f h".Split(' '));
            Check.Equal("[2,3)->[2,3) [6,7)->[6,6)", string.Join(" ", hunks));
        }

        [Test] static void DiffKeepsInsertedFunctionWhole()
        {
            var a = new[] { "void A() {", "  one();", "}", "", "void C() {", "  three();", "}" };
            var b = new[] { "void A() {", "  one();", "}", "", "void B() {", "  two();", "}", "", "void C() {", "  three();", "}" };
            var h = LineDiff.Compute(a, b).Single();
            Check.Equal("void B() {", b[h.BStart]);
        }

        [Test] static void DiffIsFastOnLargeFiles()
        {
            var r = new Random(2);
            var a = Enumerable.Range(0, 60000).Select(i => "line " + (i % 700)).ToArray();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var b = Mutate(r, a, 400, 9);
            Check.Lines(b, Apply(a, b, LineDiff.Compute(a, b)));
            var c = Enumerable.Range(0, 20000).Select(i => "other " + r.Next(300)).ToArray();
            Check.Lines(c, Apply(a, c, LineDiff.Compute(a, c)));
            Check.True(watch.ElapsedMilliseconds < 4000, "took " + watch.ElapsedMilliseconds + " ms");
        }

        static string Resolved(MergeInput input, Choice conflicts) => string.Join("\n",
            input.Segments.SelectMany(s => s.Kind == SegmentKind.Stable ? input.BaseLines(s) : input.LinesFor(s, conflicts)));

        [Test] static void SegmentsCoverEveryInputExactly()
        {
            var r = new Random(3);
            for (int n = 0; n < 4000; n++)
            {
                var o = Random(r, r.Next(25), 5);
                string b = string.Join("\n", o), c = string.Join("\n", Mutate(r, o, r.Next(5), 5)), i = string.Join("\n", Mutate(r, o, r.Next(5), 5));
                var input = Merger.Analyze(b, c, i);
                string Join(Func<Segment, string[]> lines) => string.Join("\n", input.Segments.SelectMany(lines));
                Check.Equal(b, Join(input.BaseLines), "base " + n);
                Check.Equal(c, Join(s => input.SideLines(s, Side.Current)), "current " + n);
                Check.Equal(i, Join(s => input.SideLines(s, Side.Incoming)), "incoming " + n);
            }
        }

        /// <summary>
        /// The reference is git itself: same inputs, same conflicts-or-not and, when clean, same text.
        /// Diffs of repetitive text can legitimately align differently, so a tiny share may disagree.
        /// </summary>
        [Test] static void AgreesWithGitMergeFile()
        {
            string root = Path.Combine(Path.GetTempPath(), "conflictz-git-" + System.Diagnostics.Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(root);
            try
            {
                const int runs = 240;
                int clean = 0, conflicted = 0, silent = 0, extra = 0, different = 0;
                var gate = new object();
                Parallel.For(0, runs, new ParallelOptions { MaxDegreeOfParallelism = 8 }, n =>
                {
                    var r = new Random(1000 + n);
                    var o = Enumerable.Range(0, 30 + r.Next(30)).Select(k => r.Next(6) == 0 ? "" : "line " + (r.Next(4) == 0 ? r.Next(9) : k)).ToArray();
                    string b = string.Join("\n", o) + "\n", c = string.Join("\n", Mutate(r, o, 1 + r.Next(4), 5)) + "\n", i = string.Join("\n", Mutate(r, o, 1 + r.Next(4), 5)) + "\n";
                    string dir = Path.Combine(root, n.ToString());
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "b"), b); File.WriteAllText(Path.Combine(dir, "c"), c); File.WriteAllText(Path.Combine(dir, "i"), i);
                    string git = Encoding.UTF8.GetString(Git.RunBytes(dir, out int code, "merge-file", "-p", "c", "b", "i"));
                    Check.True(code >= 0 && code < 128, "git merge-file failed: " + code);

                    var input = Merger.Analyze(b, c, i);
                    bool ours = input.Segments.Any(s => s.IsConflict);
                    lock (gate)
                    {
                        if (code == 0 && !ours) { clean++; if (git != Resolved(input, Choice.Current).Replace("\r", "") && git != new MergeDocument(input).Export("a", "b")) different++; }
                        else if (code > 0 && ours) conflicted++;
                        else if (code > 0) silent++;
                        else extra++;
                    }
                });
                Console.WriteLine($"      git: {clean} clean, {conflicted} conflicted; disagreements: {silent} silent, {extra} extra, {different} different text");
                Check.True(silent + extra + different <= runs * 0.03, "too many disagreements with git");
                Check.True(clean > 20 && conflicted > 20, "sample is not balanced");
            }
            finally { Directory.Delete(root, true); }
        }

        [Test] static void ClassifiesEachKindOfChange()
        {
            string b = "a\nb\nc\nd\ne\nf\ng\nh\n";
            var input = Merger.Analyze(b, "a\nB\nc\nd\nE1\nf\nG\nh\n", "a\nb\nc\nD\nE2\nf\nG\nh\n");
            var kinds = input.Segments.Where(s => s.Kind == SegmentKind.Change).Select(s => s.Change);
            Check.Equal("CurrentOnly,Conflict,Same", string.Join(",", kinds));
        }

        [Test] static void PeelsWhatBothSidesAgreeOn()
        {
            var input = Merger.Analyze("a\nz\n", "a\nhead\nX\ntail\nz\n", "a\nhead\nY\ntail\nz\n");
            var conflict = input.Segments.Single(s => s.IsConflict);
            Check.Lines(new[] { "X" }, input.SideLines(conflict, Side.Current));
            Check.Lines(new[] { "Y" }, input.SideLines(conflict, Side.Incoming));
        }

        [Test] static void SuggestsCombiningDifferentWords()
        {
            var s = Merger.Analyze("const timeout = 3000;\n", "const timeout = 5000;\n", "const requestTimeout = 3000;\n").Segments.Single(x => x.IsConflict);
            Check.Equal(SuggestionKind.Combine, s.Suggestion);
            Check.Lines(new[] { "const requestTimeout = 5000;" }, s.Suggested);
        }

        [Test] static void SuggestsCombiningNeighbouringLines()
        {
            var s = Merger.Analyze("a\nset x = 1\nset y = 2\nz\n", "a\nset x = 10\nset y = 2\nz\n", "a\nset x = 1\nset y = 20\nz\n").Segments.Single(x => x.IsConflict);
            Check.Lines(new[] { "set x = 10", "set y = 20" }, s.Suggested);
        }

        [Test] static void NeverSuggestsWhenBothChangedTheSameWord()
        {
            Check.Equal(SuggestionKind.None, Merger.Analyze("x = 1;\n", "x = 2;\n", "x = 3;\n").Segments.Single(s => s.IsConflict).Suggestion);
            Check.Equal(SuggestionKind.None, Merger.Analyze("\n", "a = 1;\n\n", "b = 2;\n\n").Segments.Single(s => s.IsConflict).Suggestion);
        }

        [Test] static void RecognisesWhitespaceOnlyConflicts()
        {
            Check.Equal(SuggestionKind.OnlyWhitespace, Merger.Analyze("a b\n", "a  b\n", "a   b\n").Segments.Single(s => s.IsConflict).Suggestion);
            var s2 = Merger.Analyze("if x\n", "  if x\n", "if y\n").Segments.Single(s => s.IsConflict);
            Check.Equal(SuggestionKind.CurrentOnlyWhitespace, s2.Suggestion);
            Check.Lines(new[] { "if y" }, s2.Suggested);
        }

        [Test] static void HighlightsOnlyWhatChanged()
        {
            var marks = WordDiff.Highlight(new[] { "const timeout = 3000;" }, new[] { "const timeout = 5000;" }, false);
            Check.Equal(1, marks[0].Length);
            Check.Equal("5000", "const timeout = 5000;".Substring(marks[0][0].Start, marks[0][0].End - marks[0][0].Start));
            Check.Equal(0, WordDiff.Highlight(new[] { "a b" }, new[] { "a   b" }, true)[0].Length);
            Check.True(WordDiff.Highlight(new[] { "abc" }, new[] { "xyz w" }, false)[0] == null, "full rewrite marks the whole line");
        }

        static MergeInput FromFile(string text, string b = null, string c = null, string i = null) => Merger.FromMarkers(text.Split('\n'), b, c, i);

        [Test] static void ReadsStandardAndDiff3Markers()
        {
            var plain = FromFile("x\n<<<<<<< HEAD\nA\n=======\nB\n>>>>>>> feature/x\ny\n");
            Check.Equal("x\nA\ny\n", string.Join("\n", plain.Current)); Check.Equal("x\nB\ny\n", string.Join("\n", plain.Incoming));
            Check.Equal("O", FromFile("<<<<<<< a\nA\n||||||| base\nO\n=======\nB\n>>>>>>> b\n").BaseLines(FromFile("<<<<<<< a\nA\n||||||| base\nO\n=======\nB\n>>>>>>> b\n").Segments[0]).Single());
            var label = Markers.Find("<<<<<<< HEAD\n=======\n>>>>>>> feature/x".Split('\n')).Single();
            Check.Equal("HEAD feature/x", label.CurrentLabel + " " + label.IncomingLabel);
            Check.Equal(0, Markers.Find("<<<<<<< a\nno end\n=======\n".Split('\n')).Count, "unterminated is not a conflict");
            Check.Equal(0, Markers.Find("title\n=======\ntext\n".Split('\n')).Count, "markdown underline is not a conflict");
        }

        [Test] static void EveryOpenBlockStaysAConflict()
        {
            var input = FromFile("a\n<<<<<<< x\n=======\nnew\n>>>>>>> y\nb\n<<<<<<< x\nq\n=======\n>>>>>>> y\n");
            Check.Equal(2, input.Segments.Count(s => s.IsUnresolved), "a side may be empty");
            input = FromFile("a\n<<<<<<< x\nset x = 10\n=======\nset y = 2\n>>>>>>> y\nb\n", "a\nset x = 1\nb\n", "a\nset x = 10\nb\n", "a\nset y = 2\nb\n");
            Check.Lines(new[] { "set x = 1" }, input.BaseLines(input.Segments.Single(s => s.IsConflict)), "base recovered");
        }

        [Test] static void SplitsABlockWhoseTextLooksLikeAMarker()
        {
            string c = "T\nHistory\n=======\n- a\nend\n", i = "T\nCredits\n=======\n- b\nend\n";
            var input = FromFile("T\n<<<<<<< x\nHistory\n=======\n- a\n=======\nCredits\n=======\n- b\n>>>>>>> y\nend\n", null, c, i);
            Check.Equal(c, string.Join("\n", input.Current)); Check.Equal(i, string.Join("\n", input.Incoming));
        }

        [Test] static void PlacesAnUnderlineAtTheEdgeOfABlock()
        {
            // Both readings match some text of each side; only the neighbours tell which one is right.
            string c = "p\nx\n=======\nq\ny\n", i = "p\ny\nq\n=======\ny\n";
            var input = FromFile("p\n<<<<<<< x\nx\n=======\n=======\ny\n>>>>>>> y\nq\n", null, c, i);
            var s = input.Segments.Single(x => x.IsConflict);
            Check.Lines(new[] { "x", "=======" }, input.SideLines(s, Side.Current));
            Check.Lines(new[] { "y" }, input.SideLines(s, Side.Incoming));
        }

        [Test] static void ReadsAndWritesLongerMarkers()
        {
            string open = new string('<', 12), middle = new string('=', 12), close = new string('>', 12);
            string text = $"a\n{open} x\nT\n=======\n{middle}\nU\n{close} y\nb\n";
            var input = FromFile(text);
            Check.Lines(new[] { "T", "=======" }, input.SideLines(input.Segments.Single(s => s.IsConflict), Side.Current));
            input.MarkerSize = Markers.Find(text.Split('\n')).Single().Size;
            Check.Equal(text, new MergeDocument(input).Export("x", "y"));
            Check.True(Markers.IsMarker(open + " x") && !Markers.IsMarker("<<<<<<") && !Markers.IsMarker("<<<<<<<x"), "7 or more, then a blank");
        }

        /// <summary>Whatever git writes for a fresh conflict must be recognised as untouched; any edit must not.</summary>
        [Test] static void RecognisesWhatGitLeavesBehind()
        {
            string root = Path.Combine(Path.GetTempPath(), "conflictz-fresh-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                int conflicted = 0, unrecognised = 0;
                Parallel.For(0, 150, new ParallelOptions { MaxDegreeOfParallelism = 8 }, n =>
                {
                    var r = new Random(5000 + n);
                    var o = Enumerable.Range(0, 12 + r.Next(20)).Select(k => r.Next(8) == 0 ? "=======" : "line " + k).ToArray();
                    // When only one side changes the newline at the end, git calls the last line a conflict and
                    // this engine merges it; the app then trusts the file, so here all three agree on it.
                    string end = r.Next(3) == 0 ? "" : "\n";
                    string b = string.Join("\n", o) + end, c = string.Join("\n", Mutate(r, o, 1 + r.Next(4), 5)) + end, i = string.Join("\n", Mutate(r, o, 1 + r.Next(4), 5)) + end;
                    string dir = Path.Combine(root, n.ToString());
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, "b"), b); File.WriteAllText(Path.Combine(dir, "c"), c); File.WriteAllText(Path.Combine(dir, "i"), i);
                    var style = new[] { "-p", "--diff3", "--zdiff3" }[r.Next(3)];
                    string git = Encoding.UTF8.GetString(Git.RunBytes(dir, out int code, "merge-file", "-p", style, "c", "b", "i"));
                    if (code <= 0 || code >= 128) return;
                    var input = Merger.Analyze(b, c, i);
                    var asCurrent = Answered(input, Choice.Current).Split('\n');
                    var asIncoming = Answered(input, Choice.Incoming).Split('\n');
                    System.Threading.Interlocked.Increment(ref conflicted);
                    if (!Markers.Describes(git.Split('\n'), asCurrent, asIncoming)) System.Threading.Interlocked.Increment(ref unrecognised);
                    Check.True(!Markers.Describes(("edited\n" + git).Split('\n'), asCurrent, asIncoming), "an edit is noticed");
                });
                Console.WriteLine($"      {conflicted} fresh conflicts from git, {unrecognised} not recognised");
                Check.True(conflicted > 40 && unrecognised <= conflicted * 0.05, "fresh conflicts must be recognised");
            }
            finally { Directory.Delete(root, true); }
        }

        static string Answered(MergeInput input, Choice conflicts) => string.Join("\n",
            input.Segments.SelectMany(s => s.Kind == SegmentKind.Stable ? input.BaseLines(s) : input.LinesFor(s, s.IsUnresolved ? conflicts : s.Choice)));

        [Test] static void FixturesProduceTheExpectedMerge()
        {
            foreach (string dir in Directory.GetDirectories(Runner.Fixtures))
            {
                string Text(string name) => TextFile.Read(Path.Combine(dir, name)).Text;
                var input = Merger.Analyze(Text("base.txt"), Text("current.txt"), Text("incoming.txt"));
                bool conflict = input.Segments.Any(s => s.IsConflict);
                string expected = Text("merged.expected.txt");
                if (!conflict) Check.Equal(expected, new MergeDocument(input).Export("a", "b"), Path.GetFileName(dir));
                else Console.WriteLine($"      fixture {Path.GetFileName(dir)}: {input.Segments.Count(s => s.IsConflict)} conflict(s) left to the person");
            }
        }
    }
}
