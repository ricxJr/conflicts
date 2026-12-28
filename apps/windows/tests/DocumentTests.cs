using System;
using System.Collections.Generic;
using System.Linq;
using Conflictz.Engine;

namespace Conflictz.Tests
{
    static class DocumentTests
    {
        static MergeDocument Sample() => new MergeDocument(Merger.Analyze("a\nb\nc\nd\ne\nf\n", "a\nB1\nc\nd\nE1\nf\n", "a\nb\nc\nd\nE2\nf\n"));
        static int Conflict(MergeDocument d) => d.Segments.First(s => s.IsConflict).Id;

        static void Verify(MergeDocument d, string context)
        {
            Check.Equal(d.Lines.Count, d.Segments.Sum(s => s.ResultCount), context + ": segments must cover the result");
            int b = 0, c = 0, i = 0;
            for (int k = 0; k < d.Segments.Length; k++)
            {
                var s = d.Segments[k];
                Check.True(s.BaseStart == b && s.CurrentStart == c && s.IncomingStart == i, context + ": inputs stay contiguous");
                b += s.BaseCount; c += s.CurrentCount; i += s.IncomingCount;
                if (s.Kind == SegmentKind.Stable) Check.Lines(d.Input.BaseLines(s), d.ResultLines(k), context + ": stable text");
                if (s.IsUnresolved) Check.Equal(0, s.ResultCount, context + ": open conflicts hold no text");
                if (s.Kind == SegmentKind.Change && s.Choice != Choice.Edited && d.Lines.Count > 1)
                    Check.Lines(d.Input.LinesFor(s, s.Choice), d.ResultLines(k), context + ": chosen text");
            }
            Check.True(b == d.Input.Base.Length && c == d.Input.Current.Length && i == d.Input.Incoming.Length, context + ": inputs fully covered");
        }

        [Test] static void ResolvesAndUndoesTextAndStateTogether()
        {
            var d = Sample();
            Check.Equal("a|B1|c|d|f|", string.Join("|", d.Lines));
            Check.Equal(1, d.UnresolvedCount);
            d.Resolve(Conflict(d), Choice.Incoming);
            Check.Equal("a|B1|c|d|E2|f|", string.Join("|", d.Lines));
            Check.Equal(0, d.UnresolvedCount);
            Check.True(d.Dirty, "dirty after resolving");
            d.Undo();
            Check.Equal(1, d.UnresolvedCount);
            Check.True(!d.Dirty, "clean after undo");
            d.Redo();
            Check.Equal("a|B1|c|d|E2|f|", string.Join("|", d.Lines));
        }

        [Test] static void CheckboxesAddUpInClickOrder()
        {
            var d = Sample();
            void Toggle(Side side) { var s = d.Segments[d.IndexOf(Conflict(d))]; d.Resolve(s.Id, MergeDocument.Toggled(s, side)); }
            Toggle(Side.Incoming); Toggle(Side.Current);
            Check.Equal("a|B1|c|d|E2|E1|f|", string.Join("|", d.Lines));
            Toggle(Side.Incoming);
            Check.Equal("a|B1|c|d|E1|f|", string.Join("|", d.Lines));
            Toggle(Side.Current);
            Check.Equal(1, d.UnresolvedCount);
        }

        [Test] static void RejectingAnAutomaticChangeGoesBackToBase()
        {
            var d = Sample();
            var s = d.Segments.First(x => x.Change == ChangeKind.CurrentOnly && x.Kind == SegmentKind.Change);
            d.Resolve(s.Id, MergeDocument.Toggled(s, Side.Current));
            Check.Equal("b", d.Lines[1]);
            d.Resolve(s.Id, MergeDocument.Toggled(d.Segments[d.IndexOf(s.Id)], Side.Current));
            Check.Equal("B1", d.Lines[1]);
        }

        [Test] static void ExportsMarkersOnlyForOpenConflicts()
        {
            var d = Sample();
            Check.Equal("a\nB1\nc\nd\n<<<<<<< main\nE1\n=======\nE2\n>>>>>>> feature\nf\n", d.Export("main", "feature"));
            d.Resolve(Conflict(d), Choice.CurrentIncoming);
            Check.Equal("a\nB1\nc\nd\nE1\nE2\nf\n", d.Export("main", "feature"));
        }

        [Test] static void TypingUndoesAsOneStep()
        {
            var d = Sample();
            for (int i = 0; i < 5; i++) d.Replace(new TextPos(2, 1 + i), new TextPos(2, 1 + i), "x", true);
            Check.Equal("cxxxxx", d.Lines[2]);
            Check.True(d.Segments.Any(s => s.Kind == SegmentKind.Manual), "manual segment tracks the edit");
            d.Undo();
            Check.Equal("c", d.Lines[2]);
            Check.True(!d.CanUndo, "one step");
        }

        [Test] static void RetypingTheOriginalClearsTheManualMark()
        {
            var d = Sample();
            d.Replace(new TextPos(2, 1), new TextPos(2, 1), "x");
            d.Replace(new TextPos(2, 1), new TextPos(2, 2), "");
            Check.True(d.Segments.All(s => s.Kind != SegmentKind.Manual), "back to stable");
            Verify(d, "retype");
        }

        [Test] static void DeletingAcrossAnOpenConflictKeepsItOpen()
        {
            var d = Sample();
            d.Replace(new TextPos(3, 0), new TextPos(4, 1), "");
            Check.Equal(1, d.UnresolvedCount);
            Verify(d, "delete across");
        }

        [Test] static void EditByHandSeedsBothVersions()
        {
            var d = Sample();
            d.EditByHand(Conflict(d));
            Check.Equal(0, d.UnresolvedCount);
            Check.Equal("a|B1|c|d|E1|E2|f|", string.Join("|", d.Lines));
        }

        [Test] static void DirtyFollowsTheSavedPoint()
        {
            var d = Sample();
            d.Resolve(Conflict(d), Choice.Current);
            d.MarkSaved();
            Check.True(!d.Dirty, "saved");
            d.Undo();
            Check.True(d.Dirty, "undone past the save");
            d.Replace(new TextPos(0, 0), new TextPos(0, 0), "z");
            d.Undo();
            Check.True(d.Dirty, "the saved state can no longer be reached");
        }

        [Test] static void TextGoesToTheSideOfAnOpenConflictWhereTheCaretIs()
        {
            var d = Sample();
            d.Replace(new TextPos(4, 0), new TextPos(4, 0), "below\n");
            Check.Equal("a\nB1\nc\nd\n<<<<<<< m\nE1\n=======\nE2\n>>>>>>> f\nbelow\nf\n", d.Export("m", "f"));
            d = Sample();
            d.Replace(new TextPos(3, 1), new TextPos(3, 1), "\nabove");
            Check.Equal("a\nB1\nc\nd\nabove\n<<<<<<< m\nE1\n=======\nE2\n>>>>>>> f\nf\n", d.Export("m", "f"));
            Check.True(Sample().OpenConflictBetween(3, 4) && !Sample().OpenConflictBetween(2, 3), "knows where the open one is");
        }

        [Test] static void UntickingACombinedSideDropsThatSide()
        {
            var d = new MergeDocument(Merger.Analyze("a = 1; b = 2;\n", "a = 9; b = 2;\n", "a = 1; b = 8;\n"));
            int id = Conflict(d);
            d.Resolve(id, Choice.Combined);
            Check.Equal("a = 9; b = 8;", d.Lines[0]);
            Check.Equal(Choice.Incoming, MergeDocument.Toggled(d.Segments[d.IndexOf(id)], Side.Current));
        }

        [Test] static void TakingAWholeFileGivesExactlyThatFile()
        {
            var r = new Random(8);
            for (int n = 0; n < 500; n++)
            {
                var o = Enumerable.Range(0, r.Next(14)).Select(_ => "l" + r.Next(6)).ToArray();
                var c = EngineTests.Mutate(r, o, r.Next(4), 4);
                var i = EngineTests.Mutate(r, o, r.Next(4), 4);
                var d = new MergeDocument(Merger.Analyze(string.Join("\n", o), string.Join("\n", c), string.Join("\n", i)));
                if (d.Lines.Count > 0) d.Replace(new TextPos(0, 0), new TextPos(d.Lines.Count / 2, 0), "typed\nby hand");
                string before = string.Join("\n", d.Lines);
                d.TakeWhole(Side.Incoming);
                Check.Equal(string.Join("\n", i), string.Join("\n", d.Lines), "run " + n);
                Verify(d, "whole " + n);
                if (d.CanUndo && string.Join("\n", d.Lines) != before) { d.Undo(); Check.Equal(before, string.Join("\n", d.Lines), "one undo brings it back"); }
                var other = EngineTests.Mutate(r, i, 3, 4);
                if (other.Length == 0) continue;
                d.TakeWhole(Side.Current, other);
                Check.Lines(other, d.Lines, "exact " + n);
                Verify(d, "exact " + n);
            }
        }

        [Test] static void RandomEditingNeverBreaksTheModel()
        {
            var r = new Random(5);
            for (int run = 0; run < 400; run++)
            {
                var o = Enumerable.Range(0, r.Next(14)).Select(_ => "l" + r.Next(6)).ToArray();
                var d = new MergeDocument(Merger.Analyze(string.Join("\n", o), string.Join("\n", EngineTests.Mutate(r, o, r.Next(4), 4)), string.Join("\n", EngineTests.Mutate(r, o, r.Next(4), 4))));
                Verify(d, "start " + run);
                var states = new List<KeyValuePair<string, Segment[]>>();
                for (int op = 0; op < 25; op++)
                {
                    string context = $"run {run} op {op}";
                    var before = new KeyValuePair<string, Segment[]>(string.Join("\n", d.Lines), d.Segments);
                    int changes = d.Segments.Count(s => s.Kind == SegmentKind.Change);
                    if (r.Next(3) == 0 && changes > 0)
                    {
                        var s = d.Segments.Where(x => x.Kind == SegmentKind.Change).ElementAt(r.Next(changes));
                        if (r.Next(5) == 0) d.EditByHand(s.Id);
                        else d.Resolve(s.Id, r.Next(4) == 0 ? Choice.Base : MergeDocument.Toggled(s, r.Next(2) == 0 ? Side.Current : Side.Incoming));
                    }
                    else
                    {
                        TextPos Pos() { if (d.Lines.Count == 0) return default; int l = r.Next(d.Lines.Count); return new TextPos(l, r.Next(d.Lines[l].Length + 1)); }
                        var a = Pos();
                        d.Replace(a, r.Next(2) == 0 ? a : Pos(), new[] { "", "\n", "q", "x\ny", "\n\n", "l1" }[r.Next(6)]);
                    }
                    Verify(d, context);
                    if (string.Join("\n", d.Lines) != before.Key || !ReferenceEquals(d.Segments, before.Value)) states.Add(before);
                }
                string final = string.Join("\n", d.Lines);
                int undone = 0;
                for (int k = states.Count - 1; k >= 0; k--, undone++)
                {
                    Check.True(d.Undo(), "undo available");
                    Check.Equal(states[k].Key, string.Join("\n", d.Lines), $"run {run} undo {k}");
                    Check.True(ReferenceEquals(states[k].Value, d.Segments), "undo restores the exact state");
                }
                Check.True(!d.CanUndo && !d.Dirty, "back to the start");
                while (d.Redo()) { }
                Check.Equal(final, string.Join("\n", d.Lines), "redo all");
            }
        }
    }
}
