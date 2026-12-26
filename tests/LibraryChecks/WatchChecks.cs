using AnimeDesk;

static class WatchChecks
{
    public static void Run(string temporaryDirectory, Action<bool, string> assert)
    {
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
}
