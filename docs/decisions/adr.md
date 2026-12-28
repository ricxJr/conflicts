# Architecture Decision Records

ADR-001 to ADR-006 come from the technical specification (§36) and were
confirmed during implementation. ADR-007+ record decisions made while building
the MVP.

## ADR-001 — Standalone desktop application

**Decision:** build an independent desktop app.
**Rationale:** integrates with any Git client via the mergetool protocol; no
IDE-specific APIs required.

## ADR-002 — `git mergetool` as the primary contract

**Decision:** the CLI accepts `--base/--current/--incoming/--result` plus the
`--local/--remote/--merged` aliases and honors the mergetool exit-code
contract.
**Rationale:** guaranteed interoperability with Git CLI, Fork, GitKraken (via
terminal), VS Code and worktrees.

## ADR-003 — Tauri instead of Electron

**Decision:** Tauri 2 + system WebView2.
**Rationale:** smaller footprint, Rust backend with least-privilege IPC
(single capability, custom commands only), native OS integration.

## ADR-004 — Monaco for rendering and editing

**Decision:** Monaco diff editors for the two top panels; Monaco editor for
the result. Workers bundled locally (no CDN).

## ADR-005 — Merge engine decoupled from Monaco

**Decision:** `@mergescope/merge-engine` is a pure TypeScript package (jsdiff
line diff + own hunk normalization, correlation, classification and
resolution application). Monaco is only a renderer.
**Rationale:** deterministic unit tests (30 tests + spec fixtures), algorithm
can be swapped later (Patience/Histogram/moves).

## ADR-006 — No network by default

**Decision:** all processing is local. CSP restricts the webview to `'self'`;
no telemetry; logs never contain file contents, full paths, repo or branch
names.

## ADR-007 — Result is derived from BASE + resolutions, not from MERGED

**Decision:** the initial result buffer is rebuilt by the engine from the
three inputs: safe groups (single-sided, same-change, independent) are
auto-applied and flagged for review; conflicting groups are emitted as
standard conflict-marker blocks. The `MERGED` file's markers are parsed for
diagnostics, and `MERGED` metadata (encoding/EOL/hash) governs saving.
**Rationale:** guarantees exact region tracking for resolution actions and
never inherits ambiguity from partially-edited marker files. Trade-off:
manual pre-edits made to `MERGED` _before_ opening MergeScope are not carried
into the initial buffer (the engine recomputes an equivalent or better
merge). Revisit if real-world usage shows people pre-edit before launching
the tool.

## ADR-008 — Region tracking via Monaco decorations

**Decision:** each conflict group owns a tracked decoration in the result
editor (`AlwaysGrowsWhenTypingAtEdges`). Actions replace the decoration's
current range; manual edits inside a region reclassify it (markers present →
unresolved; otherwise → resolved/manual).
**Rationale:** users get completely free editing of the result while
Accept/Reset actions keep working, without a custom text-anchoring layer.

## ADR-009 — Exit code semantics for "saved with markers"

**Decision:** saving a result that still contains conflict markers is allowed
(after an explicit confirmation) but the process exits with code 1, so Git
keeps the file as conflicted.
**Rationale:** spec §16.3 defines exit 1 as "canceled **or left unresolved**";
this preserves the user's partial work without lying to Git.

## ADR-010 — MSVC toolchain, NSIS installer, per-user install

**Decision:** build with `x86_64-pc-windows-msvc`; ship an NSIS installer in
per-user mode.
**Rationale:** MSVC is the supported Tauri target on Windows; per-user install
avoids elevation and matches the "developer tool" profile.

## ADR-011 — Cross-panel alignment via arithmetic view zones

**Decision:** keep the two top panels vertically aligned by inserting hatched
filler view zones (`.msr-align-filler`) after each change cluster, sized so
both panels consume the same number of rows. Filler rows are derived
arithmetically from each diff editor's own `getLineChanges()` (union-merged
into base-interval clusters), never from pixel measurement and never from the
merge engine's hunks. Scroll sync then simply mirrors `scrollTop` between the
visible (modified) editors. Alignment is disabled while "changes only"
(hidden unchanged regions) is active, where per-panel folding makes row math
meaningless; scroll sync falls back to base-line anchoring there.
**Rationale:** using Monaco's own diff keeps the filler consistent with what
is rendered (including the ignore-whitespace toggle); arithmetic zones are
font-size independent (`heightInLines`) and avoid measure/re-layout feedback
loops. The math differs per view mode: side by side only the insertion excess
adds rows; the inline view stacks removed + added rows, so every modified
line counts (see `features/diffGeometry.ts`, unit-tested).

## ADR-012 — Native Windows application instead of Tauri

**Decision:** the app is rewritten in C#/WPF on .NET Framework 4.8
(`apps/windows`). Supersedes ADR-003, ADR-004, ADR-005 and ADR-010.
**Rationale:** measured on the same machine and the same 20-line conflict, the
Tauri version used 7 processes and about 400 MB of memory; about 230 MB of that
is the WebView2 runtime itself, which no amount of front-end work removes. The
native version uses 1 process and about 30 MB, ships as one file of less
than 1 MB and needs nothing installed, because the framework is part of Windows 10
and 11. The product only ever targeted Windows, so portability was not being
used.

**Trade-off:** no path to macOS or Linux without another front end.

## ADR-013 — Software rendering by default

**Decision:** WPF draws on the CPU unless the person enables the graphics card
in the settings.
**Rationale:** the window is text and flat rectangles. Loading the Direct3D
driver triples the memory (28 MB against 91 MB in the prototype) for no visible
gain; a scroll step over three panels of 8,000 lines takes under 10 ms.

## ADR-014 — Built with what Windows and PowerShell 7 already have

**Decision:** `build.ps1` compiles with the C# compiler inside PowerShell 7
against the .NET Framework inside Windows. The tests use a runner of one file.
**Rationale:** no SDK, package restore or network, so the build behaves the same
on a locked-down corporate machine and in CI.

## ADR-015 — Open conflicts are state, not text

**Decision:** an unresolved conflict has no lines in the result; a card with the
possible answers takes its place. Markers are only written when saving with
conflicts left. Text and decisions live in immutable segments that change
together. Supersedes ADR-008.
**Rationale:** with markers as editable text, undo restored the text but not the
status, and deleting a marker by accident silently "resolved" a conflict.

## ADR-016 — Adjacent changes are conflicts, with a suggestion

**Decision:** changes on neighbouring lines count as a conflict, exactly as in
git (checked against `git merge-file` on random inputs). When the two sides
touched different words or lines, or differ only in whitespace, the card offers
the combined text; nothing is applied until the person accepts it.
**Rationale:** the earlier versions merged these silently, so the app could say
there was nothing to resolve in a file git had just reported as conflicted.

## ADR-017 — Encoding and line ends follow the file

**Decision:** files that are not valid UTF-8 are read and written with the
Windows code page; the encoding is merged three-way like the text. Line ends
come from the working file when uniform, and mixed files keep the ending of each
line. Characters the encoding cannot store stop the save with a question.
**Rationale:** the earlier versions decoded everything as UTF-8 and replaced
what did not fit, which corrupted Latin-1 sources on save.

## ADR-018 — Continue from a partly resolved file

**Decision:** when the working file no longer matches what git would generate,
the merge starts from the file (keeping what was settled) instead of from the
original versions. Supersedes the trade-off accepted in ADR-007.
**Rationale:** "save now, finish later" must not discard decisions.

## ADR-019 — JetBrains Mono everywhere, carried inside the program

**Decision:** the interface and the code use JetBrains Mono by default, in the NL
edition (no ligatures), embedded in the executable. Both fonts can be changed in
the settings.
**Rationale:** Windows does not include it, and an installer that registers fonts
would be one more thing to undo. Without ligatures, `<=` and `!=` show the
characters that are really in the file. It adds about 400 KB; the license (OFL)
allows bundling.

## ADR-020 — Renamed to conflictz

**Decision:** the app formerly called MergeScope is now conflictz: program,
folders, git tool name and menu entry.
**Consequences:** preferences are read from the old folder until the first change
and saved in the new one. Installing replaces the old Explorer entry and the git
setting, but does not remove the old program. Earlier decisions in this file
keep the name they were written with.

## ADR-021 — Authors come from the lines, not from the branch

**Decision:** every conflict names who wrote the lines of each side, using
`git blame` on the exact versions being merged (`HEAD` and `MERGE_HEAD`,
`REBASE_HEAD`, `CHERRY_PICK_HEAD`, the parent of `REVERT_HEAD` or the stash).
Removed lines are traced with `git blame --reverse`. The last commit of a branch
stays in the panel title, labelled as such.
**Rationale:** the last commit of a branch is usually by someone who never
touched the lines in conflict, so showing it as the author misled people.
**Consequences:** blame runs in the background and nothing waits for it (1 s for
6,000 lines and 3,000 commits). Its output is matched to the text on screen by
diff, so partly resolved files keep their authors and typed lines have none.
After a squash merge git only knows who squashed.
