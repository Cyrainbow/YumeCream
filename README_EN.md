# YumeCream

[中文说明](README.md) · [Version history in Chinese](CHANGELOG.md)

YumeCream is a Windows x64 app for organizing and watching your own anime collection. It starts with an empty library. You can import videos, track episodes and write reviews offline without an account. The interface is in Simplified Chinese.

**0.2.10 is a private release candidate.** No public download is available. Long-form audio and video sync, HDR output and multi-monitor behavior still need testing.

![An empty YumeCream library](docs/empty-library.png)

## Start watching

The default installer and portable package both include the same locally compiled libmpv and FFmpeg libraries, the self-contained .NET 10.0.16 desktop runtime and embedded MiSans 4.009 fonts. The optional Lean build uses system fonts and requires the x64 .NET 10 Desktop Runtime. Both variants are for private testing pending [distribution review](LICENSE-AUDIT.md).

- **Portable** — Extract `YumeCream-0.2.10-Portable.zip` to a new writable local folder. Keep `portable.flag` and all DLLs beside `YumeCream.exe`, then launch it.
- **Installer** — Run the unsigned `YumeCream-0.2.10-Setup.exe` to install the app for the current Windows user.

1. Drag a folder onto the main window or press **Ctrl + O** to select videos. A name like `Series S02E03.mkv` helps the importer identify the season and episode.
2. Review uncertain matches under **番剧库 → 待确认**. Open **文件与版本** on a title’s page to correct assignments or choose the default cut. Each cut keeps its own playback position. All cuts of an episode share its watched status.
3. Open an episode. **Space** pauses or resumes playback, **S** toggles subtitles and **F** switches full screen. Use **,** and **.** to step through frames. **Ctrl + S** saves a PNG without selectable subtitles by default. The camera menu can save both versions.

Search by title, alias, tag or pinyin with **Ctrl + K**. You can organize favorites, rate seasons, save review drafts and start a rewatch while keeping earlier history. Manual watch statuses take priority over automatic tracking.

## Privacy and network access

The library uses a local SQLite database. Videos stay in their original locations. YumeCream includes no video catalog for streaming, video downloader or cloud sync.

- **Bangumi is optional.** Automatic lookups are off by default. Metadata, artwork, seasonal listings and calendar requests may send titles, search terms, filters, public entry IDs and image URLs. The app does not send your videos, reviews or viewing history to Bangumi.
- Select **设置 → 网络与资料 → 完全离线** to stop Bangumi requests. Opening a file on a network share still accesses that share.
- Close the player and enable **设置 → 常规 → 隐私观看模式** to pause updates to playback progress, history, watch status and statistics. Existing records remain. Screenshots, clipboard content and operating system activity can still leave traces.

## Back up your library

Use **设置 → 数据与备份 → 创建完整备份** before upgrading or switching between portable and installed builds. They use separate data folders. The **unencrypted ZIP** includes file paths, reviews, settings, artwork and screenshots. Back up the videos separately. Restore only a trusted backup using **从备份恢复**.

## Build locally

Follow [DEVELOPMENT.md](DEVELOPMENT.md) to prepare the Windows x64 build tools and review the [MiSans agreement](licenses/MiSans-Agreement.pdf). Run these commands in PowerShell 7 at the repository root. The first command requires a new output directory. Skip it if you already have a verified core for this version.

```powershell
python -B build/native/core.py --output artifacts/local-core
./build/Release.ps1
```

The application source archive and the [native source and build materials](build/native/README.md) are prepared separately. The repository excludes font binaries and compiled playback libraries. The WPF project retains its original filename, `src/AnimeDesk.csproj`.

## License and dependencies

YumeCream’s own code is licensed under [GPL-3.0-only](LICENSE). Third-party components, including libmpv and MiSans, have their own terms. See [THIRD-PARTY.md](THIRD-PARTY.md) for dependency versions, notices and outstanding distribution checks.
