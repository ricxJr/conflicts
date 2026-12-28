# conflictz

Resolve Git merge conflicts by choosing, not by editing markers.

[![Stars](https://img.shields.io/github/stars/ricxJr/conflicts?style=social)](https://github.com/ricxJr/conflicts/stargazers)

_Formerly MergeScope._ If it saves you time, [a star](https://github.com/ricxJr/conflicts)
helps other people find it.

conflictz is a small native Windows app that opens a conflicted file with the
two versions side by side and the result below, always lined up. You tick what
you want to keep; the result builds itself.

![conflictz](docs/screenshot.png)

It speaks the standard `git mergetool` protocol, so it works from the Git
command line, worktrees, Fork, GitKraken and any client that can call an
external merge tool.

## Why it is easy

- **It opens on the first conflict** and says in one line why git stopped there.
- **Every answer is one click**: use one side, use both (in the order you
  click), edit by hand, or take the suggestion.
- **Suggestions**: when the two sides changed different words of a line,
  neighbouring lines or only whitespace, it shows the combined text. _Solve easy
  ones_ applies them all; `Ctrl+Z` brings everything back.
- **You see who wrote what**: each conflict names the author, date and commit of
  the lines on each side, and even who removed the ones that are gone. Click any
  line to see its author, or show them all with `Ctrl+B`.
- **Each side has a color** that follows its lines into the result, so you
  always see where a line came from.
- **You decide where things go**: swap the sides, drag panels by their title,
  put the result in the middle, below or above, show the common ancestor.
- **It looks like your editor**: 25 themes to pick from their previews, such as
  Dracula, One Dark, Tokyo Night, Catppuccin, Nord, Gruvbox, GitHub and
  Solarized, or follow Windows, or choose every color yourself.
- **It keeps your file as it was**: Windows-1252 and UTF-8/16 with or without
  BOM, CRLF, LF and even mixed line ends survive the round trip.
- **You can stop halfway**: save with conflicts left and continue later without
  losing what you already decided.

## Light

|                      | Up to 1.1 (Tauri + Monaco) | Now (native) |
| -------------------- | -------------------------- | ------------ |
| Memory, small file   | 399 MB                     | about 30 MB  |
| Processes            | 7                          | 1            |
| Program size         | 8.9 MB + 87 MB of cache    | about 700 KB |
| Runtime it relies on | WebView2                   | Windows only |

Measured on the same machine with the same conflict.

## Install

Requires Windows 10 or 11. Nothing else: the .NET Framework it uses is part of
Windows.

1. Download `conflictz-<version>.exe` from the repository's releases.
2. Open it and click **Install**, or run `conflictz-<version>.exe --install`.

That copies the program to `%LOCALAPPDATA%\conflictz`, sets it as git's merge
tool and adds an entry to the Explorer context menu, for your user only. Remove
it from the Windows list of installed apps or with `conflictz --uninstall`,
which also gives git back the merge tool it had.

Coming from MergeScope? Your preferences are brought along, and conflictz takes
its place in git and in the Explorer menu. If a client such as Fork has the path
of the old program typed in, point it to the new one; then you can uninstall
MergeScope.

Then, whenever a merge, rebase or cherry-pick stops:

```bash
git mergetool
```

You can also right-click a conflicted file in Explorer, or open the app and pick
a repository to see everything in conflict.

Guides per client: [Git](docs/integrations/git.md) ·
[Fork](docs/integrations/fork.md) · [GitKraken](docs/integrations/gitkraken.md)

## Shortcuts

| Action                           | Shortcut                |
| -------------------------------- | ----------------------- |
| Next / previous conflict         | `Alt+↓` / `Alt+↑`       |
| Use the side on the left / right | `Alt+←` / `Alt+→`       |
| Use the destination / the source | `Alt+1` / `Alt+2`       |
| Use both / the suggestion        | `Alt+3` / `Alt+4`       |
| Decide again                     | `Alt+0`                 |
| Solve the easy ones              | `Ctrl+E`                |
| Swap sides                       | `Ctrl+I`                |
| Author of each line              | `Ctrl+B`                |
| Result in line / below           | `Ctrl+1` / `Ctrl+2`     |
| Undo / redo (text and decisions) | `Ctrl+Z` / `Ctrl+Y`     |
| Find, next match                 | `Ctrl+F`, `F3`          |
| All commands                     | `Ctrl+Shift+P`          |
| Save / save and close            | `Ctrl+S` / `Ctrl+Enter` |

Except for undo, redo and `F3`, all of them can be changed in
**Settings → Shortcuts**.

## Build

Needs PowerShell 7 and nothing more:

```powershell
pwsh apps/windows/build.ps1          # apps/windows/dist/conflictz.exe
pwsh apps/windows/build.ps1 -Test    # also runs every test
```

## Repository

```
apps/windows/      The app: src/, tests/ and build.ps1
docs/              Architecture, decisions, client guides
fixtures/          Sample merges used by the tests
scripts/           Helpers for release and manual setup
apps/desktop/      Previous version (Tauri), no longer built
packages/          Merge engine of the previous version
```

See [docs/architecture/overview.md](docs/architecture/overview.md) for how it
works inside and [CONTRIBUTING.md](CONTRIBUTING.md) to change it. The
[original specification](MergeScope_Especificacao_Tecnica.md) (in Portuguese)
describes the first version and is kept as history.

## Privacy

Everything happens on your machine: no network, no telemetry. The error log
holds the error type and stack, never file contents, paths or branch names.

## License

MIT — see [LICENSE](LICENSE). The program includes the JetBrains Mono font, under
the [SIL Open Font License](apps/windows/assets/fonts/OFL.txt).
