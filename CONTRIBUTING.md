# Contributing

Thanks for wanting to help!

## Bugs and ideas

Use the [issue forms](https://github.com/Slaiberz/PCleaner/issues/new/choose). For bugs it helps a lot if you tell me your Windows version, what you clicked, and – if it exists – what's in `%LOCALAPPDATA%\PCleaner\PCleaner-Fehler.log`.

## Pull requests

Pull requests are welcome. By sending one you agree that your change can be used in PCleaner under its [license](LICENSE).

A few rules the app sticks to:

1. Nothing gets deleted unless the user chose it.
2. Anything Windows, programs or games need stays protected.
3. No network calls, no tracking.
4. Texts are short and written for normal people.

Code notes: `app/Engine.cs` has to stay C# 5 (no string interpolation, no `?.`, no LINQ) because it's compiled with the `csc.exe` that comes with Windows. All UI texts and translations are in `app/index.html` (`I18N_ROWS`).
