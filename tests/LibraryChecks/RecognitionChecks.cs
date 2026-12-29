using AnimeDesk;

static class RecognitionChecks
{
    sealed record Title(string Name, string Display);
    sealed record Release(string Prefix, string Suffix, string Extension, string Resolution);

    public static void Run(Action<bool, string> assert)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var totals = new Dictionary<string, int>();
        var failures = new Dictionary<string, int>();
        var titles = new Title[]
        {
            new("星海旅人", "星海旅人"), new("銀河鐵道旅行", "銀河鐵道旅行"),
            new("雲のむこう", "雲のむこう"), new("さくら便り", "さくら便り"),
            new("SPY×FAMILY", "SPY×FAMILY"), new("City of Wind", "City of Wind"),
            new("空の彼方 2049", "空の彼方 2049"), new("Area 88", "Area 88"),
            new("Ａｒｃａｄｅ　Ｎｉｇｈｔ", "Arcade Night"), new("First.Light", "First Light"),
            new("北極ステーション", "北極ステーション"), new("风与夏天", "风与夏天")
        };
        var releases = new Release[]
        {
            new("", "", ".MP4", ""),
            new("[ANi] ", " [1080P][AVC AAC][ABCD1234]", ".mkv", "1080p"),
            new("【山茶花字幕組】", "【４Ｋ】【ＢＤＲｉｐ】【繁日雙語】", ".m2ts", "2160p"),
            new("[Moon-Raws] ", " (1920×1080) [10bit HEVC][FLAC]", ".webm", "1080p"),
            new("[雲間工房][北極放映室] ", ".720p.WEB-DL.DDP5.1", ".avi", "720p"),
        };

        void Check(string family, string path, string title, int season, double number, string kind, string resolution, string reason = "")
        {
            var actual = MediaNames.Parse(path);
            bool unique = seen.Add(path);
            bool passed = unique && actual == new ParsedName(title, season, number, kind, resolution, reason);
            totals[family] = totals.GetValueOrDefault(family) + 1;
            if (!passed) failures[family] = failures.GetValueOrDefault(family) + 1;
            assert(passed, $"recognition [{family}] {path} → {actual}; expected {new ParsedName(title, season, number, kind, resolution, reason)}{(unique ? "" : " (duplicate path)")}");
        }

        var episodes = new (string Style, Func<string, string> Format, int Season, double Number)[]
        {
            ("hyphen", t => $"{t} - 04", 1, 4),
            ("compact season", t => $"{t}.S03E08", 3, 8),
            ("separate season", t => $"{t} S02 - E00", 2, 0),
            ("English season and bare episode", t => $"{t} Season 3 - 12", 3, 12),
            ("fullwidth", t => $"{t}　Ｓ０４Ｅ１２ｖ２", 4, 12),
            ("word episode", t => $"{t} Episode 123", 1, 123),
            ("Chinese simplified", t => $"{t} 第二季 第十五话", 2, 15),
            ("Chinese traditional", t => $"{t} 第三季 第兩話", 3, 2),
            ("Japanese season", t => $"{t} 第2期 第十二話", 2, 12),
            ("Japanese fullwidth", t => $"{t} シーズン３ ＃１０", 3, 10),
            ("English ordinal", t => $"{t} 2nd Season - 05.5v3", 2, 5.5),
            ("bracketed episode", t => $"{t} [09v2]", 1, 9),
            ("final episode", t => $"{t} - 24 END", 1, 24),
        };
        foreach (var episode in episodes)
        foreach (var title in titles)
        foreach (var release in releases)
        {
            var path = @"E:\Anime\" + release.Prefix + episode.Format(title.Name) + release.Suffix + release.Extension;
            Check("正片 · " + episode.Style, path, title.Display, episode.Season, episode.Number, "正片", release.Resolution);
        }

        var specials = new (string Marker, string Kind, double Number)[]
        {
            ("SP03", "SP", 3), ("Special 2", "SP", 2), ("番外篇 04", "SP", 4),
            ("特別編 第五話", "SP", 5), ("OVA02v2", "OVA", 2), ("ＯＡＤ　０３", "OVA", 3),
            ("NCOP01", "NCOP", 1), ("ＮＣＥＤ　０１", "NCED", 1), ("NCED", "NCED", 1),
            ("特典 06", "附加", 6), ("PV02", "附加", 2),
            ("劇場版", "剧场版", 1), ("Movie 02", "剧场版", 2), ("电影版 01", "剧场版", 1)
        };
        foreach (var special in specials)
        foreach (var title in titles)
        foreach (var release in releases.Take(3))
        {
            var path = @"E:\Anime\" + release.Prefix + title.Name + " - " + special.Marker + release.Suffix + release.Extension;
            Check(special.Kind + " · " + special.Marker, path, title.Display, 1, special.Number, special.Kind, release.Resolution);
        }

        var uncertain = new (string Label, string Suffix, int Season, string Reason)[]
        {
            ("range", "01-12", 1, "可能包含多集"),
            ("double tilde", "02～03", 1, "可能包含多集"),
            ("double plus", "E02+E03", 1, "可能包含多集"),
            ("joined episodes", "S02E02E03", 2, "可能包含多集"),
            ("repeated explicit", "S03E05 E07", 3, "可能包含多集"),
            ("Chinese double", "第七話至第八話", 1, "可能包含多集"),
            ("Chinese batch", "全12集", 1, "可能是合集"),
            ("English batch", "[Batch]", 1, "可能是合集"),
            ("unknown numbering", "", 1, "未能确定集数"),
            ("year", "2026", 1, "未能确定集数")
        };
        foreach (var entry in uncertain)
        foreach (var title in titles)
        foreach (var release in releases.Skip(2).Take(2))
        {
            var path = @"E:\Anime\" + release.Prefix + title.Name + (entry.Suffix.Length == 0 ? "" : " - " + entry.Suffix) + release.Suffix + release.Extension;
            var expectedTitle = entry.Label == "year" ? title.Display + " - 2026" : title.Display;
            Check("待确认 · " + entry.Label, path, expectedTitle, entry.Season, 1, "正片", release.Resolution, entry.Reason);
        }

        Check("目录与孤例", @"E:\Anime\86\86 - 105.mkv", "86", 1, 105, "正片", "");
        Check("目录与孤例", @"E:\Anime\[字幕组] 86 - 01 [1080p].mkv", "86", 1, 1, "正片", "1080p");
        Check("目录与孤例", @"E:\Anime\手纸\正片\第２季\ディスク\第００話.mkv", "ディスク", 1, 0, "正片", "");
        Check("目录与孤例", @"E:\Anime\手纸\正片\第２季\Disc 2\第００話.mkv", "手纸", 2, 0, "正片", "");
        Check("目录与孤例", @"E:\Anime\手纸 [2160p]\Season 02\Extras\NCED02.mkv", "手纸", 2, 2, "NCED", "2160p");
        Check("目录与孤例", @"E:\Anime\天空邮局\Season 2\天空邮局 S03E01.mkv", "天空邮局", 3, 1, "正片", "", "文件名与目录的季度不一致");
        Check("目录与孤例", @"E:\Anime\[北极工房][天空邮局][07v2][CHS&CHT].mkv", "天空邮局", 1, 7, "正片", "");
        Check("目录与孤例", @"E:\Anime\[天空邮局][第十集][AAC][1920x1080].mkv", "天空邮局", 1, 10, "正片", "1080p");
        Check("目录与孤例", @"E:\Anime\天空邮局 E12 [2025-04-21].mkv", "天空邮局", 1, 12, "正片", "");
        Check("目录与孤例", @"E:\Anime\天空邮局 - 720.mkv", "天空邮局", 1, 720, "正片", "");
        Check("目录与孤例", @"E:\Anime\天空邮局 EP2025.mkv", "天空邮局", 1, 2025, "正片", "");
        Check("目录与孤例", @"E:\Anime\天空邮局 ٠١-١٢.mkv", "天空邮局 ٠١-١٢", 1, 1, "正片", "", "未能确定集数");
        Check("目录与孤例", @"E:\Anime\天空邮局 第十二話 下篇.mkv", "天空邮局", 1, 12, "正片", "", "集数含分段标记");
        Check("目录与孤例", @"E:\Anime\天空邮局 S02 S03 E01.mkv", "天空邮局", 2, 1, "正片", "", "文件名含多个季度");
        foreach (var label in new[] { "Seasons 2-4", "Seasons 2 - 12", "Season 1-03", "Season 1 ~ 03",
            "Season 1 - 3", "Season 2 - 01-12", "Season 2 - 01 [Batch]", "Season 2 - 01 E03", "Season 2 - 01 [All Episodes]" })
            assert(MediaNames.Parse($@"E:\Anime\天空邮局 {label}.mkv").Ambiguous, $"review possible pack: {label}");
        Check("目录与孤例", @"E:\Anime\The Web - 7 [2160p HDR10+].mkv", "The Web", 1, 7, "正片", "2160p");
        Check("目录与孤例", @"E:\Anime\Movie Star - 09.mkv", "Movie Star", 1, 9, "正片", "");
        Check("目录与孤例", @"E:\Anime\劇場版「冬天信札」(3840x2160).mkv", "冬天信札", 1, 1, "剧场版", "2160p");
        Check("目录与孤例", @"E:\Anime\天空邮局 - 剧场版 雪国篇.mp4", "天空邮局 雪国篇", 1, 1, "剧场版", "");
        Check("目录与孤例", @"E:\Anime\03.mkv", "03", 1, 3, "正片", "", "未能确定番剧名");
        Check("目录与孤例", @"E:\Anime\天空邮局\BDMV\STREAM\00001.m2ts", "天空邮局", 1, 1, "正片", "", "未能确定集数");
        Check("目录与孤例", @"E:\Anime\[北极工房][天空邮局][07v2][风雪夜][1080p].mkv", "天空邮局", 1, 7, "正片", "1080p");
        Check("目录与孤例", @"E:\Anime\天空邮局 [01][02].mkv", "天空邮局", 1, 1, "正片", "", "可能包含多集");
        Check("目录与孤例", @"E:\Anime\Area 88 - 01-12.mkv", "Area 88", 1, 1, "正片", "", "可能包含多集");
        Check("目录与孤例", @"E:\Anime\天空邮局 S01E01-S01E02.mkv", "天空邮局", 1, 1, "正片", "", "可能包含多集");
        Check("目录与孤例", @"E:\Anime\天空邮局 - 11（上）.mkv", "天空邮局", 1, 11, "正片", "", "集数含分段标记");
        Check("目录与孤例", @"E:\Anime\天空邮局 - E12 [Part B].mkv", "天空邮局", 1, 12, "正片", "", "集数含分段标记");
        Check("目录与孤例", @"E:\Anime\天空邮局 - 05.123.mkv", "天空邮局 - 05 123", 1, 1, "正片", "", "未能确定集数");
        Check("目录与孤例", @"E:\Anime\新建文件夹\08.mkv", "08", 1, 8, "正片", "", "未能确定番剧名");
        Check("目录与孤例", @"E:\Anime\天空邮局 E02 - 白夜来信.mkv", "天空邮局", 1, 2, "正片", "");
        Check("目录与孤例", @"E:\Anime\天空邮局 S02E05 [8K].mkv", "天空邮局", 2, 5, "正片", "4320p");

        foreach (var folder in new[] { "BD", "HD", "BDRemux", "Episodes", "全12集", "全集", "日语版", "简中", "国语",
            "TV版", "第01-12集", "简体中文", "繁體中文", "日文版", "国日双语", "日配", "原声", @"WEB\全十二集\繁中" })
            Check("发行目录", $@"E:\Anime\Area 88\第2季\{folder}\07.mkv", "Area 88", 2, 7, "正片", "");
        Check("发行目录", @"E:\Anime\86\Season 02\BD\07.mkv", "86", 2, 7, "正片", "");
        Check("发行目录", @"E:\Anime\天空邮局\第2季\BD\天空邮局 - 07.mkv", "天空邮局", 2, 7, "正片", "");
        Check("发行目录", @"E:\Anime\天空邮局\第2季\BD\S03E07.mkv", "天空邮局", 3, 7, "正片", "", "文件名与目录的季度不一致");
        Check("发行目录", @"E:\Anime\BD\07.mkv", "07", 1, 7, "正片", "", "未能确定番剧名");
        Check("发行目录", @"E:\Anime\BD S02E07.mkv", "BD", 2, 7, "正片", "");
        Check("发行目录", @"E:\Anime\The Episodes\Season 02\07.mkv", "The Episodes", 2, 7, "正片", "");
        foreach (var folder in new[] { "Season 1-2", "Seasons 1-2", "第一季+第二季", "S01-S02",
            "S1-2", "第1-2季", "第一至二季", "第一季至第二季", "Season 1 & 2", "季 1-2" })
        {
            Check("混季目录", $@"E:\Anime\天空邮局\{folder}\07.mkv", "天空邮局", 1, 7, "正片", "", "目录含多个季度");
            Check("混季目录", $@"E:\Anime\天空邮局\{folder}\S02E07.mkv", "天空邮局", 2, 7, "正片", "");
            assert(MediaNames.Parse($@"E:\Anime\天空邮局\{folder}\S03E07.mkv").Ambiguous, "season outside mixed folder: " + folder);
        }

        Check("同季目录", @"E:\Anime\天空邮局\Season 2 第二季\07.mkv", "天空邮局", 2, 7, "正片", "");
        Check("混季目录", @"E:\Anime\天空邮局\Season 1-3\S02E07.mkv", "天空邮局", 2, 7, "正片", "");
        assert(MediaNames.Parse(@"E:\Anime\天空邮局\Season 1 & 3\S02E07.mkv").Ambiguous, "separate seasons do not imply a range");
        Check("保留标题", @"E:\Anime\TV Days\Season 2\07.mkv", "TV Days", 2, 7, "正片", "");

        foreach (var tags in new[]
        {
            "WEB-DL.AAC.2.0.H264", "WEB-DL.AAC.5.1.x265", "WEB-DL.DDP5.1.H.264", "WEB-DL.DDP.7.1.HEVC",
            "BluRay.x265.AC3.5.1", "BluRay.DTS-HD.MA.5.1.x265", "BluRay.HEVC.Main10.FLAC.2.0",
            "WEB-DL.DV.HDR10.HEVC", "WEB-DL.5.1.HEVC"
        })
        {
            Check("音视频标签", $@"E:\Anime\Area.88.S02E07.1080p.{tags}.mkv", "Area 88", 2, 7, "正片", "1080p");
            Check("音视频标签", $@"E:\Anime\天空邮局 第2季 - 07 1080p {tags.Replace('.', ' ')}.mkv", "天空邮局", 2, 7, "正片", "1080p");
        }
        Check("音视频标签", @"E:\Anime\86.S02E00.1080p.WEB-DL.DDP5.1.H.264-Team.mkv", "86", 2, 0, "正片", "1080p");
        Check("音视频标签", @"E:\Anime\海岸回声.S02E07.5.1080p.WEB-DL.H265-Team.mkv", "海岸回声", 2, 7.5, "正片", "1080p");
        Check("音视频标签", @"E:\Anime\海岸回声.S02E07.1080p.Unknown.2.0.H264.mkv", "海岸回声", 2, 7, "正片", "1080p");
        Check("音视频标签", @"E:\Anime\海岸回声.S02.SP02.1080p.AAC.2.0.H264.mkv", "海岸回声", 2, 2, "SP", "1080p");
        Check("音视频标签", @"E:\Anime\海岸回声.S02.SP02.1080p.H.264-Team.mkv", "海岸回声", 2, 2, "SP", "1080p");
        Check("音视频标签", @"E:\Anime\海岸回声 - 07 1080p WEB-DL H 264-Team.mkv", "海岸回声", 1, 7, "正片", "1080p");
        Check("音视频标签", @"E:\Anime\海岸回声 - 07.1080p.Unknown.2.0.H264.mkv", "海岸回声", 1, 7, "正片", "1080p");
        Check("音视频标签", @"E:\Anime\海岸回声 - 05.1.1080p.AAC.2.0.H264.mkv", "海岸回声", 1, 5.1, "正片", "1080p");
        Check("音视频标签", @"E:\Anime\海岸回声 - 2.0.H264.mkv", "海岸回声", 1, 2, "正片", "");
        Check("音视频标签", @"E:\Anime\海岸回声 [12.01][AAC 2.0].mkv", "海岸回声", 1, 12.01, "正片", "");
        Check("音视频标签", @"E:\Anime\86 [07][AAC 5.1].mkv", "86", 1, 7, "正片", "");
        Check("音视频标签", @"E:\Anime\Show - 02_S01E03.1080p.AAC.2.0.H264.mkv", "Show - 02", 1, 3, "正片", "1080p");
        foreach (var label in new[] { "海岸回声 - 07 [12.01]", "海岸回声 - 07 2 0 H264",
            "海岸回声.S02E07-S02E08.1080p.AAC.2.0.H.264-Team", "海岸回声.S02E07.123.1080p.AAC.2.0" })
            assert(MediaNames.Parse($@"E:\Anime\{label}.mkv").Ambiguous, "conflicting or invalid episode numbers: " + label);

        foreach (var (file, number, kind) in DiscEpisodes())
        {
            assert(!MediaNames.IsNonEpisodeAsset(file), $"keep playable disc video {file}");
            Check("光盘合集", file, show, 1, number, kind, "1080p");
        }
        Check("光盘合集", Path.Combine(box, "特典映像", "03.mkv"), "天空邮局", 1, 3, "特典", "1080p");
        Check("光盘合集", Path.Combine(box, "CD1", "01.mkv"), "天空邮局", 1, 1, "正片", "1080p");
        Check("光盘合集", @"E:\Anime\[天空邮局][OVA][AAC×2].mkv", "天空邮局", 1, 1, "OVA", "");
        Check("光盘合集", @"E:\Anime\[天空邮局][OVA][2xFLAC].mkv", "天空邮局", 1, 1, "OVA", "");
        Check("光盘合集", @"E:\Anime\天空邮局\Season 2\映像特典\02.mkv", "天空邮局", 2, 2, "特典", "");
        Check("光盘合集", @"E:\Anime\Menu - 01.mkv", "Menu", 1, 1, "正片", "");
        Check("光盘合集", @"E:\Anime\MMR - 01.mkv", "MMR", 1, 1, "正片", "");
        Check("光盘合集", @"E:\Anime\MMR Report E02.mkv", "MMR Report", 1, 2, "正片", "");
        Check("光盘合集", @"E:\Anime\Tokuten Club E03.mkv", "Tokuten Club", 1, 3, "正片", "");
        Check("光盘合集", @"E:\Anime\The Menu (2022).mkv", "The Menu", 1, 1, "正片", "", "未能确定集数");
        Check("光盘合集", DiscVideo("[CD1][01]"), show, 1, 1, "正片", "1080p");
        Check("光盘合集", DiscVideo("[Disc 2][02]"), show, 1, 2, "正片", "1080p");
        Check("光盘合集", DiscVideo("[OVA][menu]", "menu"), show, 1, 1, "OVA 菜单", "1080p");
        for (int i = 1; i <= 8; i++)
        {
            Check("光盘合集", DiscVideo($"[menu][{i:00}]", "menu"), show, 1, i, "菜单", "1080p");
            assert(MediaNames.IsNonEpisodeAsset(DiscVideo($"[menu][{i:00}]", "menu")), $"ignore disc menu {i}");
        }
        foreach (var path in new[]
        {
            DiscVideo("[OVA][menu]", "menu"), DiscVideo("[menu][01]"), DiscVideo("[CD][01]"),
            @"E:\Anime\天空邮局\menu\[menu][01].mkv", @"E:\Anime\天空邮局\menu\01.mkv", @"E:\Anime\天空邮局\BD Menu\menu02.mkv",
            @"E:\Anime\天空邮局\CDs\Track 01.mp4", @"E:\Anime\天空邮局\特典CD\Disc 2\01.mp4",
            @"E:\Anime\天空邮局\CDs\Album.mp3", @"E:\Anime\天空邮局\OST\音轨 03.mkv"
        }) assert(MediaNames.IsNonEpisodeAsset(path), $"ignore non-episode asset {path}");
        foreach (var path in new[]
        {
            DiscVideo("[01]", "CD1"), DiscVideo("[02]", "Disc 2"), DiscVideo("[03]", "CD 2"),
            DiscVideo("[01][Menu]"), @"E:\Anime\天空邮局 S02E03 [菜单].mkv",
            @"E:\Anime\Menu - 01.mkv", @"E:\Anime\The Menu (2022).mkv", @"E:\Anime\[DBD-Raws][Menu][01].mkv",
            @"E:\Anime\Menu\Menu - 01.mkv", @"E:\Anime\Menu\The Menu (2022).mkv",
            @"E:\Anime\思念的菜单 - 02.mkv", @"E:\Anime\天空邮局\CD1\01.mkv", @"E:\Anime\天空邮局\Disc 2\第00話.mkv",
            @"E:\Anime\天空邮局\OVA\OVA01.mkv", @"E:\Anime\天空邮局\特典\NCOP01.mkv"
        }) assert(!MediaNames.IsNonEpisodeAsset(path), $"keep valid video {path}");

        assert(seen.Count >= 1000, $"recognition requires at least 1000 distinct file paths, tested {seen.Count}");
        Console.WriteLine($"Filename recognition {totals.Values.Sum() - failures.Values.Sum()}/{totals.Values.Sum()} passed across {totals.Count} scenarios and {seen.Count} distinct paths.");
        foreach (var (name, count) in totals)
            Console.WriteLine($"  {name} {count - failures.GetValueOrDefault(name)}/{count}");
    }

    const string box = @"E:\Anime\[DBD-Raws][天空邮局][01-24TV全集+OVA+特典映像][1080P][BDRip][HEVC-10bit][简繁日双语外挂][FLAC][MKV]";
    const string show = "Sora no Post Office";
    static string DiscVideo(string tags, string folder = "", string audio = "FLAC") =>
        Path.Combine(box, folder, $"[DBD-Raws][{show}]{tags}[1080P][BDRip][HEVC-10bit][{audio}].mkv");

    static IEnumerable<(string File, int Number, string Kind)> DiscEpisodes()
    {
        for (int i = 1; i <= 24; i++) yield return (DiscVideo($"[{i:00}]", audio: "FLACx2"), i, "正片");
        yield return (DiscVideo("[OVA]", audio: "FLACx2"), 1, "OVA");
        for (int i = 1; i <= 2; i++)
        {
            yield return (DiscVideo($"[MMR][{i:00}]"), i, "MMR");
            yield return (DiscVideo($"[NCOP{i}]", "NCOP&NCED"), i, "NCOP");
            yield return (DiscVideo($"[NCED{i}]", "NCOP&NCED"), i, "NCED");
        }
        for (int i = 1; i <= 4; i++) yield return (DiscVideo($"[Tokuten][{i:00}]", "特典映像"), i, "特典");
        yield return (DiscVideo("[OVA][NCOP]", "NCOP&NCED"), 1, "OVA NCOP");
        yield return (DiscVideo("[OVA][NCED]", "NCOP&NCED"), 1, "OVA NCED");
        yield return (DiscVideo("[PV][01]", "PV"), 1, "附加");
    }

    static async Task ScanDisc(string temporaryDirectory, Action<bool, string> assert)
    {
        var root = Path.Combine(temporaryDirectory, Path.GetFileName(box));
        string Add(string path)
        {
            var target = Path.Combine(root, Path.GetRelativePath(box, path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, Path.GetFileName(path));
            return target;
        }
        var expected = DiscEpisodes().ToDictionary(x => Add(x.File), x => (x.Kind, x.Number));
        for (int i = 1; i <= 8; i++) Add(DiscVideo($"[menu][{i:00}]", "menu"));
        var manual = Add(DiscVideo("[OVA][menu]", "menu"));
        Add(Path.Combine(box, "CDs", "Album.mp3"));
        Add(Path.Combine(box, "CDs", "Track 01.mp4"));
        var library = new LibraryState();
        async Task Scan(string path) => LibraryScanner.Apply(library, await LibraryScanner.ScanAsync(library, [path]));
        await Scan(root);
        var season = library.Seasons.FirstOrDefault();
        assert(library.Seasons.Count == 1 && season is { Series: show, Number: 1 },
            "one disc release produces one season, without a separate audio or menu season");
        if (season == null) return;
        assert(season.Episodes.Count == 38 && season.Episodes.All(ep =>
            ep.Files is [{ Pending: false, Problem: "" } file] && expected.TryGetValue(file.Path, out var info)
            && ep.Kind == info.Kind && ep.Number == info.Number), "all 24 disc episodes and 14 extra videos are distinct");
        var original = season.Episodes.SelectMany(ep => ep.Files).Select(file => file.Id).ToArray();
        await Scan(root);
        assert(library.Seasons.Count == 1 && season.Episodes.SelectMany(ep => ep.Files)
            .Select(file => file.Id).SequenceEqual(original), "disc rescan keeps file IDs without duplication");

        await Scan(manual);
        await Scan(root);
        assert(library.Seasons.Count == 1 && season.Episodes.Count == 39 &&
            season.Episodes.Any(ep => ep.Kind == "OVA 菜单" && ep.Files is [{ Pending: false, Problem: "" } f] && f.Path == manual),
            "an explicitly imported menu is retained after folder refresh");
        library.FolderRules.Add(new(Path.GetDirectoryName(manual)!, season.Id, 0));
        await Scan(root);
        assert(library.Seasons.Count == 1 && season.Episodes.Count == 47 &&
            season.Episodes.Count(ep => ep.Kind == "菜单" && ep.Files is [{ Pending: false, Problem: "" }]) == 8,
            "a manually bound menu folder permits all of its videos without enabling album folders");
    }

    static async Task ScanEnglishSeason(string temporaryDirectory, Action<bool, string> assert)
    {
        foreach (var tagged in new[] { false, true })
        {
            string root = Directory.CreateDirectory(Path.Combine(temporaryDirectory, tagged ? "tagged" : "plain")).FullName;
            string db = Path.Combine(root, "profile");
            var paths = Enumerable.Range(1, 12).Select(n => Path.Combine(root,
                tagged ? $"[Group] Example Season 2 - {n:00} [1080p][10bit].mkv" : $"Example Season 2 - {n:00}.mkv")).ToArray();
            foreach (var path in paths) File.WriteAllText(path, Path.GetFileName(path));

            var library = new LibraryState();
            string[]? original = null;
            foreach (bool rescan in new[] { false, true })
            {
                using (var writer = new Store(db))
                    await new ImportSession(library, () => writer.Save(library)).Run(rescan ? [] : [root], false, null, rescan);
                using var reader = new Store(db);
                library = reader.Load();
                string step = $"Season 2 tagged={tagged} rescan={rescan}";
                assert(library.Seasons is [{ Series: "Example", Number: 2, Episodes.Count: 12 }], step + " one complete season");
                var episodes = library.Seasons.SelectMany(s => s.Episodes).OrderBy(e => e.Number).ToArray();
                for (int i = 0; i < paths.Length; i++)
                    assert(episodes.ElementAtOrDefault(i) is { Kind: "正片", Files: [{ Pending: false, Problem: "" } file] } episode &&
                        episode.Number == i + 1 && file.Path == paths[i], step + $" episode {i + 1}");
                var ids = episodes.SelectMany(e => e.Files).Select(f => f.Id).ToArray();
                if (original != null) assert(ids.SequenceEqual(original), step + " stable file identities");
                original = ids;
            }
        }
    }

    static void SaveProfile(string root, LibraryState library)
    {
        using var writer = new Store(Path.Combine(root, "profile"));
        writer.Save(library);
    }

    static async Task<LibraryState> ScanAndReopen(string root, LibraryState library, bool automatic = false)
    {
        await new ImportSession(library, () => SaveProfile(root, library)).Run([root], automatic, null, false);
        using var reader = new Store(Path.Combine(root, "profile"));
        return reader.Load();
    }

    static async Task ScanReleaseFolders(string temporaryDirectory, Action<bool, string> assert)
    {
        foreach (var order in new[] { "forward", "reverse", "together" })
        {
            var root = Directory.CreateDirectory(Path.Combine(temporaryDirectory, "folders-" + order)).FullName;
            var library = new LibraryState();
            var titles = new[] { ("海岸回声", 2), ("远星岛", 3), ("海岸回声", 3) };
            if (order == "reverse") Array.Reverse(titles);
            var first = "";
            foreach (var (title, number) in titles)
            {
                string folder = Directory.CreateDirectory(Path.Combine(root, title, $"第{number}季", "BD")).FullName;
                File.WriteAllText(Path.Combine(folder, "07.mkv"), title + number);
                if (order != "together") library = await ScanAndReopen(root, library);
                if (order == "together" || first != "") continue;
                var season = library.Seasons.Single();
                var episode = season.Episodes.Single();
                var file = episode.Files.Single();
                episode.PreferredFileId = first = file.Id;
                Watch.Update(library, season, episode, file, new(), 0, 6, 6, 6);
                season.Favorite = true;
                season.Rating = 8;
                SaveProfile(root, library);
            }
            library = await ScanAndReopen(root, library);
            library = await ScanAndReopen(root, library, automatic: true);
            assert(library.Seasons.Count == titles.Length && (first == "" || library.History is [{ } h] && h.FileId == first),
                $"release folders {order} separate seasons and keep the original history");
            foreach (var (title, number) in titles)
            {
                bool watched = first != "" && titles[0] == (title, number);
                assert(library.Seasons.SingleOrDefault(s => s.Series == title && s.Number == number) is
                    { Episodes: [{ Number: 7, Kind: "正片", Files: [{ Pending: false } file] } episode] } season &&
                    file.Path == Path.Combine(root, title, $"第{number}季", "BD", "07.mkv") &&
                    episode.Watched == watched && season.Favorite == watched && season.Rating == (watched ? 8 : 0) &&
                    (watched ? file.Id == first && episode.PreferredFileId == first : file.Position == 0 && episode.PreferredFileId == ""),
                    $"release folders {order} isolate ownership and watch state for {title} S{number}");
            }
        }
    }

    static async Task ScanReleaseTags(string temporaryDirectory, Action<bool, string> assert)
    {
        foreach (var order in new[] { "forward", "reverse", "together" })
        {
            var root = Directory.CreateDirectory(Path.Combine(temporaryDirectory, "tags-" + order)).FullName;
            var library = new LibraryState();
            var numbers = Enumerable.Range(1, 6);
            var paths = new Dictionary<string, int>();
            foreach (int i in order == "reverse" ? numbers.Reverse() : numbers)
            {
                var path = Path.Combine(root, $"海岸回声.S02E{i:00}.1080p.WEB-DL.AAC.2.0.H264.mkv");
                File.WriteAllText(path, Path.GetFileName(path));
                paths.Add(path, i);
                if (order != "together") library = await ScanAndReopen(root, library);
            }
            library = await ScanAndReopen(root, library);
            library = await ScanAndReopen(root, library, automatic: true);
            assert(library.Seasons is [{ Series: "海岸回声", Number: 2, Episodes.Count: 6 } season] &&
                season.Episodes.All(ep => ep is { Kind: "正片", Files: [{ Pending: false, Resolution: "1080p" } file] } &&
                    paths.Remove(file.Path, out int n) && ep.Number == n) && paths.Count == 0,
                $"release tags {order} retain each episode number and path after rescan and restart");
        }
    }

    public static async Task Scan(string temporaryDirectory, Action<bool, string> assert)
    {
        await ScanReleaseFolders(temporaryDirectory, assert);
        await ScanReleaseTags(temporaryDirectory, assert);
        await ScanEnglishSeason(temporaryDirectory, assert);
        var root = Directory.CreateDirectory(Path.Combine(temporaryDirectory, "recognition-integration")).FullName;
        var filenames = new[]
        {
            "[ANi] 天空邮局 第2期 第七話 [1080P][AAC].mkv",
            "【山茶花字幕組】天空邮局 S02E07v2【７２０Ｐ】【繁日雙語】.mp4",
            "天空邮局 S02 NCOP01 [1080p].mkv",
            "天空邮局 S02 NCED01 [1080p].mkv",
            "天空邮局 S02 08-09.mkv",
            "天空邮局 S02 E07 Part B.mkv"
        };
        foreach (var filename in filenames) File.WriteAllText(Path.Combine(root, filename), filename);

        var library = new LibraryState();
        LibraryScanner.Apply(library, await LibraryScanner.ScanAsync(library, [root]));
        var season = library.Seasons.FirstOrDefault();
        assert(library.Seasons.Count == 1 && season is { Series: "天空邮局", Number: 2 },
            "recognition scan groups release names into season 2");
        var episodes = season?.Episodes ?? [];
        var complete = episodes.Where(episode => episode.Kind == "正片" && episode.Number == 7 &&
            episode.Files.All(file => !file.Pending)).ToArray();
        assert(complete.Length == 1 && complete[0].Files.Select(file => file.Resolution).Order().SequenceEqual(["1080p", "720p"]),
            "recognition scan groups two resolutions and revisions without duplicating the episode");
        assert(episodes.Count(episode => episode.Number == 1 && episode.Kind is "NCOP" or "NCED") == 2,
            "recognition scan keeps opening and ending in distinct groups");
        assert(library.Seasons.SelectMany(entry => entry.Episodes).SelectMany(episode => episode.Files)
            .Count(file => file.Pending) == 2, "recognition scan sends double episodes and split segments to confirmation");
        await ScanDisc(temporaryDirectory, assert);
    }
}
