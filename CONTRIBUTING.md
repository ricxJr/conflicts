# Contributing to conflictz

conflictz is a local, offline app: no network, no telemetry. Please keep it
that way, and keep it light.

## Getting started

You need Windows 10 or 11 and PowerShell 7. There is no SDK to install.

```powershell
pwsh apps/windows/build.ps1 -Test                  # build and run every test (~20 s)
pwsh apps/windows/build.ps1 -Test -Filter Engine   # only some of them
apps/windows/dist/conflictz.exe --file <conflicted file>
```

The UI tests open the real window off screen and never take the focus. Set
`CONFLICTZ_SHOTS` to an existing folder to get a picture of every screen they
visit, which is the quickest way to review a visual change:

```powershell
$env:CONFLICTZ_SHOTS = "$env:TEMP\shots"; mkdir $env:CONFLICTZ_SHOTS -Force
pwsh apps/windows/build.ps1 -Test -Filter Ui
```

## Before opening a pull request

1. Run `build.ps1 -Test`. CI runs exactly the same command.
2. Add a test for what changed. Behaviour of the merge goes in `EngineTests` or
   `DocumentTests`; anything a person can click or type, in `UiTests`.
3. Describe the change and how you checked it.

## Common changes

**A text or a language.** Everything on screen comes from
`apps/windows/src/UI/Strings.cs`, one line per text with English and Portuguese.
A test checks that both exist and take the same parameters.

**A command.** Add its id to `Keys.Commands`, an action in
`MainWindow.BuildCommands` and a `cmd.<id>` text. It then shows up in the palette
and in the shortcut settings; a default shortcut is optional (`Keys.Defaults`).

**A theme.** Add a line to `Palettes.All` with the colors its authors published,
in the order explained there. It shows up in the settings by itself. Colors too
faint for text are adjusted on their own; the tests check the contrast and that
the two sides, conflicts and resolved lines never look alike.

**A color.** Add the field to `Theme`, a column to every line of `Palettes.All`
and read it in `Theme.From`. To let people change it, list its token in
`Theme.CustomTokens` and `Theme.Token`, read it in `CustomTheme` and add a
`color.<token>` text.

**Syntax highlighting.** Languages are table entries in
`apps/windows/src/UI/Highlighter.cs`.

## License

By contributing, you agree that your contributions are licensed under the
[MIT License](LICENSE).
