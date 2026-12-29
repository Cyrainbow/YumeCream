using AnimeDesk;
using Microsoft.Data.Sqlite;

static class WatchChecks
{
    public static void Run(string temporaryDirectory, Action<bool, string> assert)
    {
        CheckLegacyIntervals(temporaryDirectory, assert);
        var root = Path.Combine(temporaryDirectory, "watch-round");
        var one = new Episode { Number = 1, Files = [new(), new()] };
        var two = new Episode { Number = 2, Files = [new()] };
        var pending = new Episode { Number = 3, Files = [new() { Pending = true }] };
        var bonus = new Episode { Number = 1, Kind = "OVA", Files = [new()] };
        var season = new Season { Episodes = [one, two, pending, bonus] };
        var library = new LibraryState { Seasons = [season] };
        using (var store = new Store(root)) store.Save(library);
        var firstSession = new WatchSession();
        Watch.Update(library, season, one, one.Files[0], firstSession, 0, 24, 1440, 24);
        Watch.Update(library, season, one, one.Files[1], new(), 0, 16, 1440, 16);
        Watch.Update(library, season, two, two.Files[0], new(), 0, 19.5, 1440, 19.5);
        assert(season is { Status: "未标记", AutoStartSeconds: 59.5 }, "watch: multiple sessions and versions remain below one minute");

        Watch.Update(library, season, pending, pending.Files[0], new(), 0, 100, 100, 100);
        Watch.Update(library, season, bonus, bonus.Files[0], new(), 0, 100, 100, 100);
        Watch.Update(library, season, one, one.Files[0], firstSession, 24, 300, 1440, 1);
        Watch.Update(library, season, one, one.Files[0], firstSession, 300, 310, 1440, 10, privacy: true);
        library.Prefs.Private = true;
        Watch.Update(library, season, one, one.Files[0], firstSession, 300, 310, 1440, 10);
        library.Prefs.Private = false;
        assert(season is { Status: "未标记", AutoStartSeconds: 59.5 } && firstSession.Seconds == 24,
            "watch: pending, bonus, seek and privacy do not qualify");
        assert(!pending.Watched && pending.Files[0].Played.SequenceEqual([new Coverage(0, 100)]),
            "watch: pending playback preserves coverage without auto-marking watched");

        using (var store = new Store(root))
            foreach (var session in library.History)
                store.SavePlayback(season, session);
        using (var store = new Store(root))
        {
            library = store.Load();
            season = library.Seasons.Single();
            one = season.Episodes[0];
            var last = new WatchSession();
            Watch.Update(library, season, one, one.Files[0], last, 24, 24.5, 1440, .5);
            assert(season is { Status: "在看", AutoStartSeconds: 60 }, "watch: restart preserves valid time and crosses exactly one minute");

            Watch.Rewatch(season);
            assert(season is { Status: "在看", AutoStartSeconds: 0, Round: 2 } && library.History.Count == 6,
                "watch: rewatch resets current time and keeps past sessions");
            season.Status = "未标记";
            Watch.Update(library, season, one, one.Files[0], last, 24.5, 100, 1440, 75.5);
            Watch.Update(library, season, one, one.Files[0], new(), 0, 59, 1440, 59);
            assert(season is { Status: "未标记", AutoStartSeconds: 59 }, "watch: stale session and prior round do not count");
            season.Status = "看完";
            season.Manual = true;
            Watch.Update(library, season, one, one.Files[0], new(), 59, 60, 1440, 1);
            assert(season is { Status: "看完", AutoStartSeconds: 60 }, "watch: crossing one minute respects a manual status");
        }

        var regular = new Episode { Number = 1, Files = [new()] };
        season = new Season { Round = 3, Episodes = [regular, pending, bonus] };
        library = new LibraryState { Seasons = [season] };
        void Historical(Episode episode, int round, double seconds, string? seasonId = null) =>
            library.History.Add(new()
            {
                SeasonId = seasonId ?? season.Id, EpisodeId = episode.Id, FileId = episode.Files[0].Id,
                Round = round, Seconds = seconds
            });
        Historical(regular, 3, 35);
        Historical(regular, 2, 300);
        Historical(pending, 3, 300);
        Historical(bonus, 3, 300);
        Historical(regular, 3, 300, "other-season");
        var current = new WatchSession();
        Watch.Update(library, season, regular, regular.Files[0], current, 0, 24, 1440, 24);
        assert(season is { Status: "未标记", AutoStartSeconds: 59 }, "watch: old-library recovery includes only this round's regular confirmed history");
        Historical(regular, 3, 200);
        Watch.Update(library, season, regular, regular.Files[0], current, 24, 24.5, 1440, .5);
        assert(season is { Status: "未标记", AutoStartSeconds: 59.5 }, "watch: a running counter is independent of repeated history scans");
        library.Prefs.AutoStart = false;
        Watch.Update(library, season, regular, regular.Files[0], current, 24.5, 26, 1440, 1.5);
        assert(season is { Status: "未标记", AutoStartSeconds: 60 }, "watch: disabling automatic start preserves current status");
    }

    static void CheckLegacyIntervals(string root, Action<bool,string> check)
    {
        var cut = new MediaFile { Played = [new(70, 80), null!, new(0, 30), new(20, 50), new(0, double.PositiveInfinity)] };
        var episode = new Episode { Files = [cut] };
        var owner = new Season { Round = 2, Episodes = [episode] };
        var library = new LibraryState { Seasons = [owner] };
        Watch.Update(library, owner, episode, cut, new(), 50, 60, 100, 10, privacy: true);
        Watch.Update(library, owner, episode, cut, new() { Seconds = 1, Round = 1 }, 50, 60, 100, 10);
        check(cut.Played.Count == 5 && library.History.Count == 0, "private and late reports cannot repair or count coverage");
        Watch.Update(library, owner, episode, cut, new(), 50, 60, 100, 10);
        check(cut.Played.SequenceEqual([new Coverage(0, 60), new Coverage(70, 80)]) && !episode.Watched &&
            library.History.Single().Seconds == 10, "live recovery preserves gaps and counts new time only");
        cut.Played = [new(0, 9000), new(80, 100.01)];
        Watch.Update(library, owner, episode, cut, new(), 0, 1, 100, 1);
        check(!episode.Watched && cut.Played.SequenceEqual([new Coverage(0, 1), new Coverage(80, 100.01)]),
            "discard impossible endpoints without rejecting sub-frame duration drift");

        // Change the persisted row so backup validation, restore and startup all see the same old record.
        foreach (var kind in new[] { "missing", "null", "mixed", "wrongType" })
        {
            var source = Path.Combine(root, "interval-" + kind);
            var archive = source + ".zip";
            var restored = source + "-restore";
            var file = new MediaFile { Position = 2, Duration = 35 };
            var ep = new Episode { Number = 1, Files = [file], PreferredFileId = file.Id };
            var season = new Season { Status = "看完", Manual = true, Round = 3, Episodes = [ep] };
            var previous = new WatchSession { SeasonId = season.Id, EpisodeId = ep.Id, FileId = file.Id,
                Round = 2, Position = 2, Seconds = 2 };
            using (var db = new Store(source))
            {
                db.Save(new() { Seasons = [season], History = [previous] });
                using var sqlite = new SqliteConnection(new SqliteConnectionStringBuilder {
                    DataSource = Path.Combine(source, "library.sqlite3"), Pooling = false }.ToString());
                sqlite.Open();
                using var command = sqlite.CreateCommand();
                const string path = "$.Episodes[0].Files[0].Played";
                string value = kind switch {
                    "mixed" => """[{"Start":6,"End":10},null,{"Start":0,"End":7},{"Start":12,"End":11},{"Start":-15,"End":20}]""",
                    "wrongType" => "{}",
                    _ => "null"
                };
                string update = kind == "missing" ? $"json_remove(payload,'{path}')" : $"json_set(payload,'{path}',json($value))";
                if (kind != "missing") command.Parameters.AddWithValue("$value", value);
                command.CommandText = $"UPDATE records SET payload={update} WHERE kind='season'";
                check(command.ExecuteNonQuery() == 1, "coverage fixture " + kind);
                db.Backup(archive);
            }
            using (var db = new Store(restored))
            {
                if (kind == "wrongType")
                {
                    db.Save(new() { Seasons = [new() { Name = "untouched" }] });
                    bool rejected = false;
                    try { db.Preview(archive); }
                    catch (InvalidDataException ex) { rejected = ex.Message.Contains("观看区间"); }
                    check(rejected && db.Load().Seasons.Single().Name == "untouched", "invalid coverage shape rejected before restore");
                    continue;
                }
                _ = db.Preview(archive);
                db.Restore(archive);
            }
            using (var db = new Store(restored))
            {
                var state = db.Load();
                season = state.Seasons.Single();
                ep = season.Episodes.Single();
                file = ep.Files.Single();
                check((kind == "mixed" ? file.Played is [{ Start: 0, End: 10 }] : file.Played is []) &&
                    !ep.Watched && ep.PreferredFileId == file.Id && file.Position == 2 &&
                    state.History.Single().Id == previous.Id, "recover intervals without inferring completion " + kind);
                var session = new WatchSession();
                Watch.Update(state, season, ep, file, session, 0, 31, 35, 15.5);
                check(!ep.Watched && session.Seconds == 15.5, "2x playback below threshold " + kind);
                Watch.Update(state, season, ep, file, session, 31, 31.5, 35, .25);
                db.SavePlayback(season, session);
            }
            using var reopen = new Store(restored);
            var saved = reopen.Load();
            var reopened = saved.Seasons.Single();
            check(reopened is { Manual: true, Status: "看完", Round: 3, AutoStartSeconds: 15.75 } &&
                reopened.Episodes.Single() is { Watched: true, Files: [{ Position: 31.5, Played: [{ Start: 0, End: 31.5 }] }] } &&
                saved.History.Count == 2 && saved.History.Single(s => s.Round == 3).Seconds == 15.75,
                "90 percent watched and unique elapsed time after restart " + kind);
        }
    }
}
