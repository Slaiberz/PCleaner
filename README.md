<p align="center">
  <img src="docs/banner.jpg" alt="PCleaner – see what fills up your PC and clean it up in minutes" width="100%">
</p>

<p align="center">
  <a href="https://github.com/Slaiberz/PCleaner/releases/latest"><img src="https://img.shields.io/github/v/release/Slaiberz/PCleaner?label=download&color=b02a58" alt="Download"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/price-free-2ea44f" alt="Free">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-lightgrey" alt="MIT license"></a>
</p>

# PCleaner

**Your PC is full and you don't know why?** PCleaner shows you exactly what is eating your storage – games, programs, junk, duplicates, things you haven't touched in years – and lets you clean it up in a few clicks.

- 🔍 **Full overview** – one scan, and you see where every gigabyte goes
- 🧠 **Knows what your PC needs** – Windows files, programs, games and save files are protected and never offered for deletion
- ✅ **You decide** – nothing is deleted without you ticking it and confirming it. Out of the box, nothing runs on its own
- ♻️ **Undo** – deleted files go to the Recycle Bin, and the history lets you bring them back with one click
- 🌍 **5 languages** – English, Deutsch, Русский, Español, Français
- 🪶 **Tiny** – a single ~0.5 MB exe, no installer, no ads, no tracking

## Download

1. Go to [**Releases**](https://github.com/Slaiberz/PCleaner/releases/latest) and download **`PCleaner.exe`**.
2. Double-click it. That's it – no installation needed.

> **Windows shows "Windows protected your PC"?** That happens with every new app that isn't signed with a paid certificate. Click **More info → Run anyway**. The full source code is right here, so you can check exactly what the app does – or build it yourself (see below).

**Requirements:** Windows 10 or 11 (64-bit). Everything else is already built into Windows.

## Screenshots

<p align="center">
  <img src="docs/overview-light.jpg" alt="Overview" width="49%">
  <img src="docs/overview-dark.jpg" alt="Overview in dark mode" width="49%">
</p>
<p align="center">
  <img src="docs/cleanup-plan.jpg" alt="Cleanup plan" width="49%">
  <img src="docs/games-dark.jpg" alt="Games from all launchers" width="49%">
</p>
<p align="center">
  <img src="docs/programs.jpg" alt="Uninstall several programs at once" width="49%">
  <img src="docs/settings.jpg" alt="Settings" width="49%">
</p>

## Features

| | |
|---|---|
| **Cleanup plan** | Recommends what can go – sorted into "safe" and "check first" – and runs it step by step after you confirm. |
| **Games** | Finds games from Steam, Epic, Xbox, EA, Ubisoft, Riot, Battle.net, GOG & more, shows when you last played, uninstalls via the launcher or moves a game to another drive. |
| **Programs** | All installed programs with size and last use. Select several and uninstall them one after another. Drivers & runtimes are marked as "needed". |
| **Junk & cache** | Temp files, browser cache, shader cache, crash dumps, Windows Update leftovers and more. |
| **Leftovers** | Folders of games and apps that were uninstalled but left files behind. |
| **Large & old files** | Your biggest files and the ones you haven't opened in months or years. |
| **Duplicates & similar images** | Identical files (compared by content) and near-identical photos/screenshots. |
| **Folders** | Click through your drives and see which folder takes how much space. |
| **Startup apps** | Turn programs that start with Windows on or off. |
| **Drives** | Health and temperature of your SSDs/HDDs. |
| **History** | Everything the app cleaned up – with one-click restore from the Recycle Bin. |
| **Optional automation** | Reminder or automatic cleanup of safe junk, and a warning when a drive gets full. Off by default. |

## Privacy

PCleaner runs **completely offline** on your PC. It does not collect, send or upload anything. The interface runs in a small window that only listens on your own computer (`localhost`) and is protected with a random key on every start. Your settings and history stay in `%LOCALAPPDATA%\PCleaner`.

## Feedback & ideas

Found a bug or have an idea? 💡

- [**Open an issue**](https://github.com/Slaiberz/PCleaner/issues/new/choose) – the best way, everyone can see and discuss it
- or write an email to **pcleaner.app@gmail.com**

You can also find both links in the app under **Settings → About PCleaner**.

## Build it yourself

You don't need Visual Studio or any download – the C# compiler is part of Windows.

1. Download this repository (green **Code** button → **Download ZIP**) and unzip it.
2. Double-click **`build.cmd`**.
3. `PCleaner.exe` appears in the same folder.

For development you can also run **`run-dev.cmd`** – it starts the app straight from the source files without building an exe.

### How it works

| File | What it is |
|---|---|
| `app/Engine.cs` | The engine: scanning, game/program detection, deleting with safety rules, history, settings and a tiny local web server |
| `app/index.html` | The whole interface (HTML/CSS/JavaScript, including all translations) |
| `app/Program.cs` | Start of the exe: opens the window, admin restart, optional automation |
| `app/ImageTools.cs` | Thumbnails and the "similar images" comparison |
| `app/build.ps1` | Build script (uses `csc.exe` from .NET Framework 4.x) |
| `app/start.ps1` | Runs the app from source via PowerShell (development) |

The engine is written in C# 5 so it compiles with the compiler that ships with every Windows 10/11 PC.

## Contributing

Pull requests are welcome! Please read [CONTRIBUTING.md](CONTRIBUTING.md) first. The most important rule: **nothing may ever be deleted without the user choosing it.**

## License

[MIT](LICENSE) – free to use, change and share.

---

<p align="center">Made with ❤️ in Germany</p>
