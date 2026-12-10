# Contributing to PCleaner

Thanks for helping! Every bug report, idea and pull request makes the app better.

## Reporting bugs and ideas

Use the [issue templates](https://github.com/Slaiberz/PCleaner/issues/new/choose). For bugs, please include:

- your Windows version (Windows 10 / 11)
- what you clicked and what happened
- the file `%LOCALAPPDATA%\PCleaner\PCleaner-Fehler.log`, if it exists

## Ground rules

1. **Nothing is deleted without the user choosing it.** No automatic deletion unless the user turned it on in the settings.
2. **Safety first.** Anything Windows, programs or games need must stay protected (`ProtectReason` and `MarkNeeded` in `Engine.cs`).
3. **Offline only.** No telemetry, no tracking, no network calls except opening links the user clicks.
4. **Keep it simple.** The app is for normal people, not just tech experts – short, friendly texts.

## Code

- `app/Engine.cs` must stay **C# 5** (no `$"..."`, no `?.`, no `=>` members, no LINQ) so it compiles with the `csc.exe` that ships with Windows.
- The interface is one file: `app/index.html`. All texts are written in German first; translations live in the `I18N_ROWS` table in the same file as `[German, English, Russian, Spanish, French]`. When you add a text, please add a row.
- Build with `build.cmd`, or run from source with `run-dev.cmd`.

## Pull requests

1. Fork the repository and create a branch.
2. Make your change and test it on a real Windows PC.
3. Open a pull request and describe what you changed and why.
