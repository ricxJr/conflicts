# Architecture overview

One process, one window, no dependencies beyond the .NET Framework that ships
with Windows. The code lives in `apps/windows/src`.

```mermaid
flowchart TB
    Git[Git or a Git client] -->|four paths| Cli[Cli]
    Explorer[Explorer or start page] -->|one path| Cli
    Cli --> Session[Session: read files, pick the starting point]
    Session --> TextFile[TextFile: encoding and line ends]
    Session --> Merger[Merger: diff both sides, build segments]
    Merger --> Document[MergeDocument: result text, decisions, undo]
    Document --> Workspace[Workspace: layout, navigation, decisions]
    Workspace --> Panes[CodePane, three or four]
    Workspace --> Around[Conflict list, overview bars, toolbars]
    Document -->|Export| Save[OutputFormat and FileWriter]
    Save -->|exit code| Git
```

## Engine (no UI, no files)

| File               | Responsibility                                                             |
| ------------------ | -------------------------------------------------------------------------- |
| `LineDiff.cs`      | Line diff: unique-line anchors, Myers in the gaps, git's slider compaction |
| `WordDiff.cs`      | Highlights inside a line and the three-way merge at word level             |
| `Merge.cs`         | Turns two diffs into segments, classifies them, finds suggestions          |
| `MergeDocument.cs` | The editable result: text and decisions change and undo together           |
| `Markers.cs`       | Reads and writes git conflict markers                                      |

A **segment** is a run of lines tracked across base, both sides and result. It
is stable (equal everywhere), a change, or stable text the person rewrote.
Segments are immutable: an edit replaces some of them, and undo puts the old
array back. An open conflict has no lines in the result.

## IO

| File             | Responsibility                                                         |
| ---------------- | ---------------------------------------------------------------------- |
| `TextFile.cs`    | Decode, choose the output format three-way, encode, write atomically   |
| `Session.cs`     | Where the three versions come from: arguments, git index or markers    |
| `Git.cs`         | Fixed-argument git calls: side names, index versions, conflicted files |
| `Blame.cs`       | Who wrote or removed each line, matched to the text on screen          |
| `Integration.cs` | Install, git configuration, Explorer menu                              |
| `Settings.cs`    | `%APPDATA%\conflictz\settings.json`, keeping keys it does not know    |

## UI

| File              | Responsibility                                                         |
| ----------------- | ---------------------------------------------------------------------- |
| `RowMap.cs`       | Same number of rows per segment in every panel, which is the alignment |
| `CodePane.cs`     | Paints the visible rows of one panel; for the result, also the editor  |
| `ConflictCard.cs` | Stands in the result where a decision is missing                       |
| `LinePainter.cs`  | Cached drawing of lines, characters to pixels and back                 |
| `Workspace.cs`    | State shared by the panels: scroll, active conflict, decisions         |
| `MainWindow.cs`   | Window, toolbars, panel arrangement, saving                            |
| `Overlays.cs`     | Dialogs, view menu, find, palette, settings, start page                |
| `Controls.cs`     | Self-painting button, menus, split panel                               |
| `Theme.cs`        | Colors and fonts in effect, readable contrast for every palette        |
| `Palettes.cs`     | The colors of each ready-made theme                                    |
| `ThemeCard.cs`    | Preview of a theme in the settings                                     |

Panels in the same group share a `RowMap` and one scroll position, so they
cannot drift apart. When the result sits below or above the sides it has rows of
its own, and the two groups follow each other by segment.

## Flows

**Open.** Read and decode the files, diff, show the window. Branch and commit
names come from git in the background; the merge never waits for them.

**Decide.** Click, key or menu → `MergeDocument.Apply` swaps the lines and the
segment in one undo step → rows are rebuilt and everything repaints.

**Save.** Ask if conflicts are left → check that nobody else changed the file →
encode → write next to it and swap → exit code 0 only when nothing is open.
