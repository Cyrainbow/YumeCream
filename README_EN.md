<p align="center"><img src="src/Art/YumeCream-Cloud01.png" width="92" alt="YumeCream Cream Cloud icon"></p>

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
- Press `Ctrl + P` in the player to switch to a silent mini player. Double-click the mini player to pause and hide it.
- Search titles, aliases, tags and pinyin. Save favorites, rate seasons, write reviews and revisit watch history.
- Optionally fetch artwork and metadata from Bangumi. The app works offline and does not host or upload videos.

| Library | Episode progress |
| --- | --- |
| [![Dark library](docs/screenshots/library.png)](docs/screenshots/library.png) | [![Light episode browser](docs/screenshots/episodes.png)](docs/screenshots/episodes.png) |

## Build on Windows

The unreleased 0.2.19 candidate targets Windows x64 with the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). For published downloads, see [GitHub Releases](https://github.com/Cyrainbow/YumeCream/releases). Follow the [build guide](DEVELOPMENT.md) to install the prerequisites. In a full clone, run `./build/StartDev.ps1 -InstallGuard` in PowerShell 7 to build and launch an isolated development copy.

To build both packages locally, install the additional [packaging tools](packaging/README.md) and run the following commands.

~~~powershell
./build/get-mpv.ps1
./build/PrepareNsis.ps1
./build/Release.ps1 -OutputDir artifacts/Release
~~~

The installer and portable archive include the same player, built from pinned mpv and FFmpeg sources. First playback works offline. The app includes Source Han Sans CN for offline use. If you opt in to [MiSans from Xiaomi](https://hyperos.mi.com/font/download), it switches automatically after a verified download. Offline mode pauses retries. See the [packaging notes](packaging/README.md) for the matching application, player and database sources.

Use a full backup to move a library between machines or installation types. Backups can contain private paths and screenshots, are unencrypted and exclude video files. Keep them private.

YumeCream code is licensed under [GPL-3.0-only](LICENSE). Third-party materials retain their own terms. See [notices](THIRD-PARTY.md), [distribution review](LICENSE-AUDIT.md) and [contributing](CONTRIBUTING.md).
