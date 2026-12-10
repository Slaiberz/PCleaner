<p align="center">
  <img src="docs/banner.jpg" alt="PCleaner" width="100%">
</p>

# PCleaner

A free Windows app that shows you what's filling up your PC and helps you clean it up.

My PC was almost full and I had no idea why. The tools I found either looked like they were made in 2005 or tried to sell me a "PC booster" after the first scan. So I built my own: one scan, a clear picture of where the space went, and nothing gets deleted unless you tick it yourself.

**[Download the latest version](https://github.com/Slaiberz/PCleaner/releases/latest)** – it's a single `PCleaner.exe`, no installer. Windows 10 or 11.

<p align="center">
  <img src="docs/overview-light.jpg" alt="Overview" width="49%">
  <img src="docs/overview-dark.jpg" alt="Overview, dark mode" width="49%">
</p>

## What it does

**Shows where your space goes.** Games, programs, your own files, app data and Windows itself, split up so you can see what's actually worth looking at.

**Finds your games.** Steam, Epic, Xbox, EA, Ubisoft, Riot, Battle.net, GOG and others, with the date you last played. You can uninstall them through their launcher or move them to another drive.

**Programs.** Everything that's installed, with size and when you last used it. You can select a few and uninstall them one after another. Drivers and runtimes are marked so you don't remove something important by accident.

**Junk.** Temp files, browser cache, shader cache, crash dumps, Windows Update leftovers, and folders that uninstalled games and apps left behind.

**Big, old and duplicate files.** Your largest files, files you haven't opened in years, exact duplicates and near-identical photos.

**Cleanup plan.** If you don't want to go through everything, the app suggests what can go, split into "safe" and "check first". You decide what stays in the plan.

Also: startup apps, drive health, and a history where you can restore anything that went to the Recycle Bin.

<p align="center">
  <img src="docs/cleanup-plan.jpg" alt="Cleanup plan" width="49%">
  <img src="docs/games-dark.jpg" alt="Games" width="49%">
</p>

## Is it safe?

That was the main thing I cared about.

- Nothing is deleted without you choosing it and confirming it. Automatic cleaning exists, but it's off unless you turn it on.
- Files go to the Recycle Bin by default, and you can restore them from the history page.
- Files that Windows, your programs or your games need are detected and never shown as deletable.
- The app works completely offline. It doesn't send anything anywhere – no account, no tracking, no ads.

The source code is in this repository, so you can check all of this yourself.

## "Windows protected your PC"

You'll probably see this the first time you start it. Windows shows it for new apps that aren't signed with a paid certificate. Click **More info → Run anyway**.

## Languages

English, German, Russian, Spanish and French. You pick one on the first start and can change it later in the settings. Light and dark mode are in there too.

<p align="center">
  <img src="docs/programs.jpg" alt="Programs" width="49%">
  <img src="docs/settings.jpg" alt="Settings" width="49%">
</p>

## Feedback

If something doesn't work or you have an idea, [open an issue](https://github.com/Slaiberz/PCleaner/issues/new/choose) or email me at **pcleaner.exe@gmail.com**. German is fine too.

## Support

PCleaner is free and will stay free, without ads. If it saved you some space and you want to say thanks, you can [buy me a coffee on Ko-fi](https://ko-fi.com/pcleaner). Totally optional – a star on GitHub or telling a friend helps too.

## License

PCleaner is free to use, and the code is public so you can see what it does. It is **not** open source: please don't copy, re-upload, modify and publish, or sell it. Details in the [LICENSE](LICENSE).
