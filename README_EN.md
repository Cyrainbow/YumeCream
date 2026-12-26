<p align="center"><img src="src/Art/YumeCream-A4.png" width="92" alt="YumeCream icon"></p>

<h1 align="center">YumeCream</h1>

<p align="center"><strong>A local anime library for Windows. Pick up where you left off.</strong></p>
<p align="center">Windows x64 · Offline playback · No account required</p>
<p align="center"><a href="README.md">简体中文</a> · <a href="docs/screenshots/README.md">Screenshots</a> · <a href="docs/RELEASE.md">Release notes</a> · <a href="DEVELOPMENT.md">Build guide</a></p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/home-dark.png">
  <img src="docs/screenshots/home-light.png" width="100%" alt="Resume an episode and browse recent additions">
</picture>

<sub>Windows screenshots use a fictional library and original artwork. The app starts with an empty library. The interface is in Simplified Chinese.</sub>

## From folders to episodes

Drag in a folder to organize local videos by series, season and episode. A name like `Coastal Breeze S01E06.mkv` helps with matching. Correct a misplaced special or select a preferred cut from the episode details.

- Resume the exact file and position. Replaying an episode preserves a manually completed season.
- Switch subtitles, audio tracks and playback speed. Pause and step through frames with `,` and `.`. Press `Ctrl + S` to capture a frame without selectable subtitles. Burned-in text remains visible.
- Search titles, aliases, tags and pinyin. Save favorites, rate seasons, write reviews and revisit watch history.
- Optionally fetch artwork and metadata from Bangumi. The app works offline and does not host or upload videos.

| Library | Episode progress |
| --- | --- |
| [![Dark library](docs/screenshots/library.png)](docs/screenshots/library.png) | [![Light episode browser](docs/screenshots/episodes.png)](docs/screenshots/episodes.png) |

## Build on Windows

Version 0.2.12 targets Windows x64 with the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Follow the [build guide](DEVELOPMENT.md) to install the prerequisites. In a fresh checkout, run these commands in PowerShell 7.

~~~powershell
./build/PrepareNsis.ps1
./build/Release.ps1 -Public -OutputDir artifacts/Public
~~~

During installation or at first playback, choose a verified local component or fetch the [third-party Windows build listed by mpv](https://mpv.io/installation/). After setup the player works offline. You can also opt in to [MiSans from Xiaomi](https://hyperos.mi.com/font/zh/download/) or keep your system font. Public packages exclude the player libraries, runtime and font files. See [packaging notes](packaging/README.md).

Use a full backup to move a library between machines or installation types. Backups can contain private paths and screenshots, are unencrypted and exclude video files. Keep them private.

YumeCream code is licensed under [GPL-3.0-only](LICENSE). Third-party materials retain their own terms. See [notices](THIRD-PARTY.md), [distribution review](LICENSE-AUDIT.md) and [contributing](CONTRIBUTING.md).
