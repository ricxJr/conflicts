# Git integration

conflictz implements the standard `git mergetool` external-tool contract
(RF-001, spec §17): Git hands it the four files (`$BASE`, `$LOCAL`, `$REMOTE`,
`$MERGED`) and interprets the process exit code.

## Global configuration (Windows)

The quick way is to let the program do it (this is also what **Install** does on
its start page):

```powershell
conflictz.exe --install
```

To set it up by hand:

```bash
git config --global merge.tool conflictz

git config --global mergetool.conflictz.cmd \
  '"C:/Users/<your-user>/AppData/Local/conflictz/conflictz.exe" --base "$BASE" --current "$LOCAL" --incoming "$REMOTE" --result "$MERGED"'

git config --global mergetool.conflictz.trustExitCode true
git config --global mergetool.prompt false
git config --global mergetool.keepBackup false
```

Equivalent `.gitconfig` block:

```ini
[merge]
    tool = conflictz

[mergetool "conflictz"]
    cmd = "\"C:/Users/<your-user>/AppData/Local/conflictz/conflictz.exe\" --base \"$BASE\" --current \"$LOCAL\" --incoming \"$REMOTE\" --result \"$MERGED\""
    trustExitCode = true

[mergetool]
    prompt = false
    keepBackup = false
```

> Adjust the executable path if you built from source
> (`apps/windows/dist/conflictz.exe`) or keep the program somewhere else.

## Usage

```bash
git mergetool                                # all conflicted files, one at a time
git mergetool src/services/OrderService.ts   # a specific file
```

With `trustExitCode = true`:

- **Save and close (exit 0)** → Git marks the file resolved (staging remains a
  separate, explicit `git add`, per spec §26).
- **Cancel / close without saving (exit 1)** → the conflict stays pending.

## Exit codes

| Code | Meaning                                |
| ---: | -------------------------------------- |
|    0 | Saved with every conflict resolved     |
|    1 | Canceled, or saved with conflicts left |
|    2 | Invalid arguments                      |
|    3 | Read failure                           |

A failed save does not end the program: it says what happened and keeps your
work on screen so you can try again.

## Rebase and cherry-pick

The panels are titled **Destination** (the version you already have, git's
`LOCAL`/ours) and **Source** (the version being brought in, `REMOTE`/theirs),
followed by the branch name. During a rebase git swaps the roles: the
destination is the branch you are rebasing onto and the source is your own
commit. The operation in progress is shown in the top bar.

## Worktrees

Each conflictz process is fully independent — no shared global state — so
multiple instances can resolve conflicts in different worktrees at the same
time. Detection handles `.git` being a _file_ (worktree pointer) as well as a
directory.

## Diagnostics

```bash
conflictz doctor
```

Shows the version, the executable in use, git, the configured merge tool and
whether the Explorer menu points to this program.
