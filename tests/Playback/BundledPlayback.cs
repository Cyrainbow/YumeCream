#if VERIFY
// BundledPlayback.ps1 links this file as the verification entry point in its
// disposable copy. The application, its SQLite store and libmpv are real.
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static AnimeDesk.Ui;

namespace AnimeDesk;

static class PlaybackProbe
{
    internal static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        File.AppendAllText(Path.Combine(App.Root, "verify.log"), "OK " + name + "\n");
    }

    internal static async Task Wait(Func<bool> condition, string name)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed.TotalSeconds > 20) throw new TimeoutException(name);
            await Task.Delay(50);
        }
        Require(true, name);
    }
}

internal sealed partial class Shell
{
    async Task Verify()
    {
        var log = Local("verify.log");
        try
        {
            var phase = Environment.GetEnvironmentVariable("YC_TEST_PHASE");
            var media = Path.Combine(AppContext.BaseDirectory, "fixture");
            PlaybackProbe.Require(App.Test && App.Portable && App.Root == Path.Combine(AppContext.BaseDirectory, "profile") &&
                phase is "first" or "restart", "isolated verification build");
            if (phase == "first")
            {
                PlaybackProbe.Require(SubtitleChecks.Run() == 0, "subtitle names, priorities and ambiguous matches");
                PlaybackProbe.Require(state.Seasons.Count == 0, "fresh local library");
                pref.Offline = true;
                pref.WatchFolders = false;
                await Import([media]);
                new PlayerPrefs {
                    Software = true, Width = 720, Height = 405,
                    Left = SystemParameters.VirtualScreenLeft + 30, Top = SystemParameters.VirtualScreenTop + 30
                }.Save(App.Root);
            }
            PlaybackProbe.Require(File.Exists(Path.Combine(AppContext.BaseDirectory,"libmpv-2.dll")) && !LocalPlayerCore.IsLoaded, "bundled core present and lazy");
            var season = state.Seasons.Single();
            var intro = season.Episodes.Single(e => e.Number == 1);
            var episode = season.Episodes.Single(e => e.Number == 2);
            var file = episode.Files.Single();
            PlaybackProbe.Require(season.Episodes.Count == 2 && intro.Kind == "正片" && episode.Kind == "正片" &&
                !file.Pending && file.Problem == "" && pref.Offline, "consecutive episodes recognized in offline library");
            if (phase == "restart")
            {
                var history = state.History.Single();
                PlaybackProbe.Require(history.FileId == file.Id && history.Seconds > 0 &&
                    Math.Abs(history.Position - 12) < .1 && Math.Abs(file.Position - 12) < .1,
                    "history and position restored from SQLite");
                CheckPictures(file.Id);
            }

            // Open episode 2 directly on the first launch. On restart, let the
            // same code as the library's Continue button select it.
            Play(season, phase == "first" ? episode : null, silent:true);
            await PlaybackProbe.Wait(() => player != null, "real player opened");
            PlaybackProbe.Require(LocalPlayerCore.IsLoaded, "verified bundled player loaded");
            var active = player!;
            if (phase == "first")
            {
                await active.VerifyDecoding(0);
                await PlaybackProbe.Wait(() => state.History.Any(h => h.Seconds > 0), "watch time recorded");
                await active.VerifySubtitles();
                await PlaybackProbe.Wait(() => state.Captures.Count == 2, "two captures in library");
                CheckPictures(file.Id);
            }
            else
            {
                await active.VerifyDecoding(7);
                await active.PauseAtTwelve();
                await active.VerifyRememberedLanguage();
            }
            active.Close();
            PlaybackProbe.Require(player == null, "player closed");
            if (phase == "restart")
            {
                PlaybackProbe.Require(Math.Abs(file.Position - 12) < .1, "resume point before replay");
                Play(season, intro, silent:true);
                await PlaybackProbe.Wait(() => player != null, "episode 1 reopened");
                var replay = player!;
                await replay.VerifyAutoNext(file.Id);
                replay.Close();
                PlaybackProbe.Require(file.Position > 7, "automatic transition does not reset episode 2 progress");
            }
            File.AppendAllText(log, $"PASS {phase}\n");
            Close();
        }
        catch (Exception ex)
        {
            File.AppendAllText(log, "FAIL " + ex + "\n");
            Application.Current.Shutdown(4);
        }
    }

    void CheckPictures(string fileId)
    {
        byte[] Pixels(bool subtitles)
        {
            var shot = state.Captures.Single(c => c.Subtitles == subtitles);
            using var stream = File.OpenRead(Local(shot.Path));
            var image = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            PlaybackProbe.Require(shot.FileId == fileId && Math.Abs(shot.Position - 12) < .1 &&
                image.PixelWidth == 960 && image.PixelHeight == 540, "source-size PNG at 12s");
            var pixels = new byte[960 * 540];
            new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0).CopyPixels(pixels, 960, 0);
            return pixels;
        }
        var clean = Pixels(false);
        var withSubs = Pixels(true);
        // The fixture has a moving pattern above an entirely black lower band.
        const int split = 960 * 320;
        PlaybackProbe.Require(clean.AsSpan(0, split).SequenceEqual(withSubs.AsSpan(0, split)) &&
            clean.Take(split).Count(p => p > 160) > 1000 && !clean.Skip(split).Any(p => p > 120) &&
            withSubs.Skip(split).Count(p => p > 160) > 100, "same decoded frame and distinct subtitle pixels");
    }
}

public sealed partial class PlayerWindow
{
    internal async Task VerifyDecoding(double start)
    {
        await PlaybackProbe.Wait(() => _loaded && _seekTarget == null, "initial seek settled");
        PlaybackProbe.Require(Math.Abs(_start - start) < .1, $"target {_start:F2}s, expected {start:F2}s");
        await PlaybackProbe.Wait(() => _loaded && _seekTarget == null && Core.Number("time-pos") >= start + .2,
            $"decoder advancing from {start}s");
        PlaybackProbe.Require(_hasVideo && Core.Number("vid") > 0 && Core.Number("aid") > 0 &&
            Math.Abs(_duration - 30) < .2 && Core.Number("time-pos") < start + 4,
            "video and audio selected at expected resume position");
    }

    internal async Task VerifyAutoNext(string secondId)
    {
        await PlaybackProbe.Wait(() => _loaded && _index == 0 && Position > 0, "episode 1 playing");
        PlaybackProbe.Require(!Tracks(false).Any(), "no leaked subtitles from episode 2");
        await PlaybackProbe.Wait(() => _loaded && _index == 1 && Current.Id == secondId,
            "episode 1 ended and episode 2 started automatically");
        await VerifyDecoding(7);
        await VerifyRememberedLanguage();
    }

    internal async Task VerifyRememberedLanguage() =>
        await PlaybackProbe.Wait(() => Core.Get("sub-text").Contains("SECOND") && Core.Flag("sub-visibility"),
            "manual language wins over automatic bilingual preference");

    internal async Task PauseAtTwelve()
    {
        TogglePause();
        Jump(12);
        await PlaybackProbe.Wait(() => _seekTarget == null && Core.Flag("pause") &&
            Math.Abs(Position - 12) < .1, "paused on the frame at 12s");
    }

    internal async Task VerifySubtitles()
    {
        await PauseAtTwelve();
        await PlaybackProbe.Wait(() => Core.Get("sub-text").Contains("FIRST"), "bilingual sidecar wins at paused frame");
        PlaybackProbe.Require(Tracks(false).Count==4 && Tracks(false).All(t=>!t.File.Contains(".SP01.")),
            "only episode 2 sidecars loaded");
        ToggleSub();
        PlaybackProbe.Require(!Core.Flag("sub-visibility"), "subtitle off");
        ToggleSub();
        PlaybackProbe.Require(Core.Flag("sub-visibility") && _track.Subtitle=="", "visibility toggle leaves default automatic");
        var alternate = Tracks(false).Single(t => t.External && t.File.EndsWith(".en.srt", StringComparison.OrdinalIgnoreCase));
        Menu("字幕", true);
        var button = _ui.Options.Children.OfType<Button>().Single(b => b.ToolTip as string == alternate.File);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await PlaybackProbe.Wait(() => Core.Get("sub-text").Contains("SECOND") && Core.Flag("sub-visibility"),
            "second subtitle selected through menu");
        Capture(false, CaptureMode.Both);
    }
}
#endif
