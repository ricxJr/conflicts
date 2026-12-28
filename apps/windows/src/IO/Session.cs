using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Conflictz.Engine;

namespace Conflictz.IO
{
    /// <summary>The given file has nothing to resolve.</summary>
    public sealed class NoConflictException : Exception { }

    /// <summary>Someone else wrote the result file after it was opened.</summary>
    public sealed class ChangedOnDiskException : Exception { }

    /// <summary>One merge: where its texts came from and how the result goes back.</summary>
    public sealed class Session
    {
        public Cli Cli;
        public string ResultPath;
        public TextFile Base, Current, Incoming;
        public MergeInput Input;
        public OutputFormat Format;
        public bool IsBinary;
        /// <summary>Opened by itself while git still lists it as conflicted, so git needs to be told when it is done.</summary>
        public bool NeedsGitAdd;
        /// <summary>One side deleted the file: the question is whether it stays, not how its lines merge.</summary>
        public bool IsDeletion;
        /// <summary>For a deletion, what the side that kept the file has (null when both let go of this path).</summary>
        public byte[] Survivor;
        public bool DeletedInCurrent;
        /// <summary>No markers left and not equal to any version: someone already finished this by hand.</summary>
        public bool LooksFinished;
        /// <summary>The working file has pieces of markers but no complete block: edited, and not finished.</summary>
        public bool LooksBroken;
        /// <summary>Labels already used by the markers in the file.</summary>
        public string CurrentMarker, IncomingMarker;
        /// <summary>Lines of the two sides that look like markers but are legitimate text.</summary>
        public HashSet<string> OwnMarkers = new HashSet<string>();
        /// <summary>The input was rebuilt from a partly resolved file, so its sides are not the original ones.</summary>
        public bool Continues;
        TextFile working;
        string diskHash;
        bool backedUp;

        public static Session Open(Cli cli)
        {
            var session = new Session { Cli = cli, ResultPath = Path.GetFullPath(cli.Result) };
            var stages = cli.SingleFile ? Git.ReadStages(session.ResultPath) : null;
            session.NeedsGitAdd = stages != null;
            // A file renamed on both sides has a single version in git, yet its text on disk is in conflict.
            bool marked = stages != null && File.Exists(session.ResultPath) && Markers.Find(Merger.SplitLines(TextFile.Read(session.ResultPath).Text)).Count > 0;
            if (stages != null && (stages.Current == null || stages.Incoming == null) && !marked)
            {
                session.IsDeletion = true;
                session.DeletedInCurrent = stages.Current == null;
                session.Survivor = stages.Current ?? stages.Incoming;
                return session;
            }

            if (stages != null && (stages.Current == null || stages.Incoming == null)) stages = null;

            var result = session.working = TextFile.Read(session.ResultPath);
            session.diskHash = TextFile.Hash(result.Bytes);
            var lines = Merger.SplitLines(result.Text);
            var blocks = Markers.Find(lines);
            if (cli.SingleFile && stages == null && blocks.Count == 0) throw new NoConflictException();
            session.CurrentMarker = blocks.FirstOrDefault()?.CurrentLabel;
            session.IncomingMarker = blocks.FirstOrDefault()?.IncomingLabel;

            if (cli.SingleFile && stages == null)
            {
                session.Current = session.Incoming = result;
                session.Format = OutputFormat.Choose(null, result, result);
                session.IsBinary = result.IsBinary;
                if (!session.IsBinary) session.Input = Merger.FromMarkers(lines, null, null, null);
            }
            else
            {
                session.Base = stages != null ? (stages.Base == null ? null : TextFile.Decode(stages.Base)) : cli.Base == null ? null : TextFile.Read(cli.Base);
                session.Current = stages != null ? TextFile.Decode(stages.Current) : TextFile.Read(cli.Current);
                session.Incoming = stages != null ? TextFile.Decode(stages.Incoming) : TextFile.Read(cli.Incoming);
                session.IsBinary = session.Current.IsBinary || session.Incoming.IsBinary || (session.Base != null && session.Base.IsBinary);
                session.Format = OutputFormat.Choose(session.Base, session.Current, session.Incoming);
                if (!session.IsBinary) session.PickStart(result, blocks.Count > 0);
            }
            if (result.HasEol && result.MixedCrlf == null)
            {
                // Git already settled on one line end for the working file; autocrlf may have changed the copies we compare.
                session.Format.Eol = result.Eol;
                session.Format.MixedSources.Clear();
            }
            if (session.IsBinary) return session;
            session.SetMarkerStyle(blocks);
            return session;
        }

        /// <summary>
        /// Starts from the original versions when the working file is just what git left there.
        /// Otherwise part of the conflicts was settled earlier, and that work must survive.
        /// </summary>
        void PickStart(TextFile result, bool marked)
        {
            Input = Merger.Analyze(Base?.Text, Current.Text, Incoming.Text);
            foreach (var side in new[] { Input.Current, Input.Incoming }) OwnMarkers.UnionWith(side.Where(Markers.IsMarker));
            if (!marked)
            {
                var versions = new List<string> { Current.Text, Incoming.Text, Base?.Text, "" };
                // Without conflicts there is a single possible merge, and git has probably written it already.
                if (!Input.Segments.Any(s => s.IsConflict)) versions.Add(With(Input, Choice.Current));
                if (result.IsBinary || versions.Contains(result.Text)) return;
                LooksBroken = Merger.SplitLines(result.Text).Any(l => Markers.IsMarker(l) && !OwnMarkers.Contains(l));
                LooksFinished = !LooksBroken;
                return;
            }
            // Compared as bytes, like git does: encodings and byte order marks may differ between the versions.
            var raw = Merger.Analyze(Base == null ? null : TextFile.RawText(Base.Bytes), TextFile.RawText(Current.Bytes), TextFile.RawText(Incoming.Bytes));
            bool untouched = Markers.Describes(Merger.SplitLines(TextFile.RawText(result.Bytes)),
                Merger.SplitLines(With(raw, Choice.Current)), Merger.SplitLines(With(raw, Choice.Incoming)));
            if (!untouched) ContinueFromFile();
        }

        /// <summary>Works on the file as it is on disk instead of on the original versions.</summary>
        public void ContinueFromFile()
        {
            Continues = true;
            LooksBroken = false;
            // Git pastes bytes of both sides; only then can lines of one file have different encodings.
            // UTF-16 is never pasted, and cannot be cut at line breaks.
            bool pasted = Current.Encoding != Incoming.Encoding && (working.Encoding == TextEncoding.Utf8 || working.Encoding == TextEncoding.Utf8Bom || working.Encoding == TextEncoding.Ansi);
            var lines = Merger.SplitLines(pasted ? TextFile.DecodeByLine(working.Bytes) : working.Text);
            Input = Merger.FromMarkers(lines, Base?.Text, Current.Text, Incoming.Text);
            SetMarkerStyle(Markers.Find(lines));
        }

        /// <summary>Conflicts left open go back to the file the way they came.</summary>
        void SetMarkerStyle(List<Markers.Block> blocks)
        {
            Input.MarkersShowBase = blocks.Any(b => b.Bar >= 0);
            if (blocks.Count > 0) Input.MarkerSize = blocks[0].Size;
        }

        /// <summary>The automatic merge with every open conflict answered the same way.</summary>
        static string With(MergeInput input, Choice choice) => string.Join("\n", input.Segments.SelectMany(s =>
            s.Kind == SegmentKind.Stable ? input.BaseLines(s) : input.LinesFor(s, s.IsUnresolved ? choice : s.Choice)));

        /// <summary>Writes the result. Throws <see cref="ChangedOnDiskException"/> unless told to overwrite.</summary>
        public void Save(string text, bool overwrite, bool backup) => SaveBytes(Format.Encode(text), overwrite, backup);

        public void SaveBytes(byte[] bytes, bool overwrite, bool backup)
        {
            if (!overwrite && File.Exists(ResultPath) && TextFile.Hash(File.ReadAllBytes(ResultPath)) != diskHash) throw new ChangedOnDiskException();
            // The copy worth keeping is the file as it was found, not the previous save.
            FileWriter.Write(ResultPath, bytes, backup && !Cli.NoBackup && !backedUp);
            backedUp = true;
            diskHash = TextFile.Hash(bytes);
        }

        /// <summary>The surviving file on disk still has pieces of conflict markers in it.</summary>
        public bool SurvivorHasMarkers()
        {
            if (!File.Exists(ResultPath)) return false;
            var own = new HashSet<string>(Survivor == null ? new string[0] : Merger.SplitLines(TextFile.Decode(Survivor).Text).Where(Markers.IsMarker));
            return Merger.SplitLines(TextFile.Read(ResultPath).Text).Any(l => Markers.IsMarker(l) && !own.Contains(l));
        }

        /// <summary>Keeps a file the other side deleted: as it is on disk, or as that side had it.</summary>
        public void KeepSurvivor()
        {
            if (!File.Exists(ResultPath)) File.WriteAllBytes(ResultPath, Survivor);
        }
    }
}
