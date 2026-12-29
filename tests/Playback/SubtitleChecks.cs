using System.IO;

namespace AnimeDesk;

// Only filenames and track metadata are needed. No player, user profile or media.
internal static class SubtitleChecks
{
    internal static int Run()
    {
        int count=0;
        var failures=new List<string>();
        void Check(bool pass,string name)
        {
            count++;
            if(!pass)failures.Add(name);
        }
        var root=Directory.CreateTempSubdirectory("YumeCream-subs-");
        try
        {
            string Put(string dir,string name)
            {
                var path=Path.Combine(root.FullName,dir,name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path,"fixture");
                return path;
            }
            void Match(string name,string video,string[] expected,params string[] others)
            {
                var path=Put(name,video);
                foreach(var file in others.Concat(expected))Put(name,file);
                var found=SubtitleFiles.For(path,CancellationToken.None)
                    .Select(f=>Path.GetRelativePath(Path.GetDirectoryName(path)!,f).Replace('\\','/')).ToList();
                Check(found.Count==expected.Length && found.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expected),
                    $"{name}: expected [{string.Join(", ",expected)}], found [{string.Join(", ",found)}]");
            }

            // Exercise all episodes in one directory, with the same codec suffixes
            // as real multi-audio releases. Build the expected names independently.
            string Stem(int ep)=>$"[组][海岸来信][{ep:00}][1080P][BDRip][HEVC-10bit][{(ep==1?"FLACx2":"FLAC")}]";
            var videos=new List<string>();
            for(int ep=1;ep<=24;ep++)
            {
                videos.Add(Put("season",Stem(ep)+".mkv"));
                Put("season",Stem(ep)+".tcjp.ass");
                Put("season",Stem(ep)+".scjp.ass");
            }
            for(int ep=1;ep<=24;ep++)
            {
                var files=SubtitleFiles.For(videos[ep-1],CancellationToken.None).Select(Path.GetFileName).ToArray();
                Check(files.Length==2 && files.Contains(Stem(ep)+".scjp.ass") && files.Contains(Stem(ep)+".tcjp.ass"),
                    $"episode {ep:D2} must match its own pair only");
            }
            Check(!SubtitleFiles.For(videos[0],new CancellationToken(true)).Any(),"cancelled scan");

            Match("case","Series - 03.mkv",["series - 03.ScJp.ASS","Series - 03.TCJP.SSA"],
                "series - 04.scjp.ass","series - 03.ass.bak","series - 03.scjp.txt");
            Match("mixed","[A] Series [03][720p][10bit].mkv",["Subs/[B] Series [03].chs_jp.ass"],
                "Subs/[B] Series [13].chs_jp.ass","Subs/[B] Another Series [03].chs_jp.ass");
            Match("simple","[A] Series [03][720p][10bit].mkv",["Subtitles/03.chs.srt"],
                "Subtitles/04.chs.srt","Subtitles/10.chs.srt","Subtitles/720.chs.srt");
            Match("languageDir","Series - 01.mkv",["Subs/简体/Series - 01.ass"],"Subs/简体/Series - 02.ass");
            Match("samePrefix","Series S02E01.mkv",["字幕/Series S02E01.zh-Hans.srt"],
                "Series S01E01.chs.ass","Series S02E010.chs.ass","Series S02E01.5.chs.ass",
                "Series S02E01 - 02.chs.ass","Series S02E01.E02.chs.ass","Series S02E01.S01.chs.ass",
                "Series S02E01.OVA.chs.ass","Series S02E01.SP01.chs.ass","Series S02E01.NCOP.chs.ass",
                "Other S02E01.chs.ass","01.chs.ass");
            Match("special","Series SP01.mkv",["Series SP01.SCJP.ass"],
                "Series 01.SCJP.ass","Series SP02.SCJP.ass","01.SCJP.ass","Series OVA01.SCJP.ass");
            Match("ambiguous","Series - 01.mkv",[],"Subs/01.CHS.ass","字幕/01.CHS.srt");
            Match("exact","Series - 01.mkv",["Series - 01.chs.srt"],"Subs/01.CHS.ass","字幕/01.CHS.srt");
            Match("crossGroup","[A][海岸来信][01][1080P][BDRip][HEVC-10bit][FLACx2].mkv",
                ["[B][海岸来信][01].简日.ass","[B][海岸来信][01].繁日.ass"],
                "[B][别的作品][01].简体.ass","[B][海岸来信][11].简体.ass","[B][海岸来信][01.5].简体.ass");
            Match("chineseSeason","海岸来信 第2季 第03集.mkv",["海岸来信 S02E03.简体中文.ass","海岸来信 第2季 第03话.繁體中文.ass"],
                "海岸来信 第1季 第03集.简日.ass","海岸来信 第2季 第13集.简日.ass",
                "海岸来信 第2季 第03集-04集.简日.ass","海岸来信 第03集.简日.ass","海岸来信 第2季 第03集 特典.ass");
            string[] seasons=["Series S02E01","Series Season 2 - 01","Series 第二季 第01集","Series 第2季 第01话"];
            for(int i=0;i<seasons.Length;i++)
            for(int j=0;j<seasons.Length;j++)
                if(i!=j)Match($"seasonAliases-{i}-{j}",seasons[i]+".mkv",[$"Subs/{seasons[j]}.scjp.srt"],
                    "Other Season 2 - 01.chs.ass","Series 第一季 第01集.chs.ass","Series Season 2 - 02.chs.ass",
                    "Series Season 2 - 01.5.chs.ass","Series 第二季 第01集.剧场版.scjp.ass","Series Season 2 - 01.OVA.ass",
                    "Series Season 2 - 01-02.chs.ass","Series 第二季 第01集-02集.cht.ass","Series - 01.chs.srt","01.chs.ass");
            const string release="[ANi] Series - 01 [1080P][Baha][WEB-DL][AAC AVC]";
            Match("releaseToPlain",release+".mkv",["[Subs] Series - 01.scjp.ass"],
                "[Subs] Another - 01.scjp.ass","[Subs] Series - 01 [Unknown].chs.srt");
            Match("plainToRelease","[Subs] Series - 01.mkv",[release+".scjp.ssa"]);
            Match("seasonWithRelease","[A] 海岸来信 Season 12 - 03.5 [Baha].mkv",["[B] 海岸来信 第十二季 第03.5話.简日.ass"],
                "海岸来信 第二季 第03.5話.简日.ass","海岸来信 S12E03.简日.ass");
            Match("seasonExact","Series Season 2 - 01.mkv",["Series Season 2 - 01.scjp.ass"],
                "Series S02E01.scjp.srt","Series 第二季 第01集.scjp.ass");
            Match("seasonTie","Series S02E01.mkv",[],"Series Season 2 - 01.scjp.srt","Series 第二季 第01集.scjp.ass");
            Match("uncertainSeasons","Series S02E01.mkv",[],"Series Season 2 - S01E01.scjp.srt",
                "Series 第二二季 第01集.scjp.ass","Series Season 2 - 01 [Provider].scjp.ass","Series 第二季 SP01.scjp.ass");
            Match("sameSeasonNumberOnly","Series 第二季 第01集.mkv",[],"Other Season 2 - 01.mkv","S02E01.scjp.srt");
            Match("bracketSeason","[A] Series [S02][01][1080p].mkv",["[B] Series [S02][01].scjp.srt"],
                "Other S02E01.chs.ass","Series [S01][01].chs.ass","Series [S02][01-02].chs.ass");
            Match("singleTitleSeason","Series S02E01.mkv",["[Series][S02][01].scjp.srt"],
                "[Other][S02][01].scjp.srt","[Other][S02E01].scjp.srt","[Other] [第二季] [第01集].scjp.srt");
            Match("groupAndTitle","[Team][Series][S02][01].mkv",["[Group][Series][S02E01].scjp.srt"],
                "[Other] (S02E01).chs.ass","[Group][Other][S02][01].chs.ass");
            Match("videoTitleOnly","[Series][S02E01].mkv",["Series 第二季 第01集.scjp.srt"],
                "Other S02E01.chs.srt");
            Match("wrongBracketTitle","Series S02E01.mkv",[],"[Other][S02][01].scjp.srt");
            Match("wrongBracketEpisode","Series S02E01.mkv",[],"[Other][S02E01].scjp.srt");
            Match("wrongBracketHan","Series S02E01.mkv",[],"[Other] [第二季] [第01集].scjp.srt");
            Match("conflictingEpisode","Series E05 Season 2 - 01.mkv",[],"S02E01.scjp.srt");
            Match("ambiguousRange","Series [01-02] 第二季 第01集.mkv",[],"S02E01.scjp.srt");
            Match("seasonOrdinal","Series Season 10 - 01.mkv",["Series 第十季 第01集.chs.srt"],"Series 第十一季 第01集.scjp.srt");
            Match("differentHanSeason","Series S01E01.mkv",["S01E01.scjp.srt"],"Other 第二季 第01集.mkv");
            Match("folders","Series - 01.mkv",["字幕/繁日/Series - 01.ass","字幕/简日/Series - 01.ass"],
                "字幕/简日/Series - 02.ass","字幕/繁日/Other - 01.ass","Other/Series - 01.chs.ass");
            Match("dates","Series - 01.mkv",["01.scjp.ass"],"20250301.chs.ass","2025-03-01.zh.ass",
                "2025.03.01.tcjp.ass","01-02.ass","01.5.chs.srt","Series - 01.5.cht.ass","Series - 01-03.chs.ass");
            Match("extras","Series - 01.mkv",[],"Series - 01.NCED01.scjp.ass","Series - 01.PV.ass",
                "Series - 01.OVA01.ass","Series - 01.特典.ass","Series - 01.特别篇.ass","Series - 01.第02集.ass");
            foreach(var format in new[]{"srt","ass","ssa"})
            {
                Match("extraOnly-"+format,"Series - 01.mkv",[],
                    $"Series - 01.剧场版.scjp.{format}",$"Series - 01.总集篇.scjp.{format}");
                Match("extraPriority-"+format,"Series S01E01.mkv",[$"Series S01E01.chs.{format}"],
                    $"Series S01E01.剧场版.scjp.{format}",$"Series S01E01.总集篇.scjp.{format}");
            }
            Match("otherEditions","Series - 01.mkv",[],"Series - 01【劇場版】.scjp.ass",
                "Series - 01.电影版.ass","Series - 01.電影版.ass","Series - 01.總集篇.ass","Series - 01.総集編.ass",
                "Series - 01.Movie.ass","Series - 01.FILM.ass","Series - 01.Recap.ass","Series - 01.scjp[Compilation].ass");
            Match("exactMovie","Series - 01.剧场版.mkv",["Series - 01.剧场版.scjp.ass"],
                "Series - 01.chs.ass","Series - 01.总集篇.scjp.ass");
            Match("exactRecap","Series - 01.总集篇.mkv",["Series - 01.总集篇.scjp.ass"],"Series - 01.chs.ass");
            Match("releaseGroup","Series - 01.mkv",["Series - 01.MovieFans.scjp.ass","Series - 01.映像组.chs.ass"]);
            Match("extraLabels","Series S01E01.mkv",["Series S01E01.chs.srt"],
                "Series S01E01.特別編.scjp.ass","Series S01E01.特别编.scjp.ass","Series S01E01.片頭.scjp.srt",
                "Series S01E01.PREVIEW.ass","Series S01E01.TOKUTEN.ass","Series S01E01.ONA.ass",
                "Series S01E01.MMR.ass","Series S01E01.剧场.ass","Series S01E01.电影.ass");
            Match("movieInGroup","[Movie-Raws] Series - 01.mkv",["Series - 01.chs.srt"]);
            Match("filmInTitle","Film Club - 01.mkv",["[Group] Film Club - 01.scjp.ass"]);
            Match("twoSeriesA","A 01.mkv",[],"B 01.mkv","01.ass");
            Match("twoSeriesB","B 01.mkv",[],"A 01.mkv","01.ass");
            Match("conflictingSeason","Series 01.mkv",[],"Series S02E01.mkv","01.ass","Series S02E01.scjp.ass");
            Match("wordSeason","Series - 01.mkv",[],"Other Season 2 - 01.mkv","字幕/01.scjp.srt");
            Match("hanSeason","Series - 01.mkv",[],"Other 第二季 第01集.mp4","字幕/01.scjp.ass");
            Match("releaseTags","Series - 01.mkv",[],"Other - 01 [1080P][Baha][WEB-DL][AAC AVC].mkv","Subs/01.scjp.ssa");
            Match("taggedExplicit","Series - 01.mkv",[],"[Team] Other S02E01 [Provider].mkv","01.ass");
            Match("numberAlone","01.mkv",[],"Other - 01.mkv","01.scjp.srt");
            Match("numberNeighbor","Other - 01.mkv",[],"01.mkv","01.scjp.srt");
            Match("uniqueNumber","01.mkv",["01.scjp.ass"],"02.mkv","02.scjp.ass");
            Match("exactWithRival","Series - 01.mkv",["Series - 01.chs.ass"],"Other Season 2 - 01.mkv","01.scjp.ass");
            Match("titleWithRival","[A] Series [01][1080p].mkv",["Subs/[B] Series [01].chs.srt"],
                "Other 第二季 第01集.mkv","Subs/01.scjp.ass");
            Match("unknownEpisode","Series - 01.mkv",[],"Other 第一集.mkv","01.scjp.ass");
            Match("filmRaws","Series - 01.mkv",[],"[Film-Raws] Other - 01.mkv","01.scjp.ass");
            Match("movieRaws","Series - 01.mkv",[],"[Movie-Raws] Other - 01.mkv","01.scjp.ass");
            Match("movieTitle","Series - 01.mkv",[],"Movie Club - 01.mkv","01.scjp.ass");
            Match("audioTags","01.mkv",["01.scjp.ass"],"02 [DDP5.1].mkv","03 [DTS5.1].mkv",
                "04 [EAC3.5.1].mkv","05 [DD+5.1].mkv","06 [DDP 5.1 Atmos].mkv","07 (v1.1).mkv");
            Match("bitDepth","Series - 10.mkv",["10.scjp.ass"],"Series - 02 [HEVC 10-bit].mkv","Series - 03 10-BIT.mkv");
            Match("audioWithRival","Series - 01.mkv",[],"Other 01 [DDP5.1].mkv","01.scjp.ass");
            Match("audioAsEpisode","02 [DDP5.1].mkv",["02 [DDP5.1].chs.srt"],"01.scjp.ass");
            Match("tagOnlyNumbers","Series - 01.mkv",[],"Other 2024 - 01END.mkv","01.scjp.ass");
            Match("pixelOnlyNumbers","Series - 01.mkv",[],"Other [1080] - 01完.mkv","01.scjp.ass");
            Match("mixedSeasonTags","Series S01E01.mkv",[],"[S02] Other S01E01.mkv","S01E01.scjp.ass");
            Match("distinctEpisodes","Series - 01.mkv",["01.scjp.ass"],"Other Season 1 - 02.mkv",
                "Other 第一季 第03集.mp4","Other - 04 [Provider].mkv","Other - 01.5.mkv","Other 02.mkv");
            Match("distinctSeasons","Series S01E01.mkv",["S01E01.scjp.ass"],"Other Season 2 - 01.mkv",
                "Other S02E01 [Provider].mkv","Other 第2季 第01集.mkv");
            Match("extraNeighbor","Series - 01.mkv",["01.scjp.ass"],"Series SP01.mkv",
                "Other OVA 01.mkv","Other - 01.剧场版.mkv","Other 第二季 特别篇 01.mkv");
            Match("overlappingRange","Series - 02.mkv",[],"Other [01-03].mkv","02.scjp.ass");
            Match("multipleRanges","Series - 05.mkv",[],"Other [01-03] [04-06].mkv","05.scjp.ass");
            Match("outsideRange","Series - 01.mkv",["01.scjp.ass"],"Other [02-04].mkv");
            Match("mergedVideo","Series [01-02].mkv",["Series [01-02].CHS.ass"],"02.scjp.ass","01.scjp.ass");
            Match("onlyExactSuffix","Series - 02.mkv",["Series - 02.mygroup.ass"],
                "Series - 02.第十集.ass","Series - 02.OVA前篇.ass","Series - 02.其他.作品.ass");
            Match("brackets","Series - 05.mkv",["Sub/Series - 05【简日双语特效】.ass"],
                "Sub/Series - 05【SP2】.ass","Sub/Series - 06【简日】.ass");

            static MpvTrack Side(int id,string tag)=>new(id,"","","ass",$"Series - 03.{tag}.ass");
            static int? Pick(params MpvTrack[] items)=>MpvTrack.Pick(items.ToList(),"",false)?.Id;
            var traditional=Side(1,"tcjp");
            var simplified=Side(2,"chs");
            var dual=Side(3,"scjp");
            foreach(var tag in new[]{"ScJp","chs_jp","CHS-JPN","GB_JP","zh-Hans.ja","简日双语","JPSC","JPN&CHS","zh_CN+ja","CHSJPN","简日双语特效","簡中+日本語"})
            {
                var track=Side(3,tag);
                Check(Pick(traditional,simplified,track)==3 && Pick(track,simplified,traditional)==3,
                    $"prefer simplified Chinese + Japanese ({tag}) regardless of enumeration order");
            }
            foreach(var tag in new[]{"SC","chs","zh-CN","zh_Hans","简体中文","GB"})
                Check(Pick(traditional,Side(2,tag))==2,$"prefer simplified Chinese ({tag}) over traditional + Japanese");
            Check(Pick(new(4,"chi","简体中文","ass",""),dual)==3,"bilingual sidecar outranks embedded simplified");
            Check(Pick(simplified,new(4,"chi","简日双语","ass",""))==4,"bilingual embedded track outranks plain simplified");
            Check(Pick(new(1,"zh","中文字幕","ass","Series - 01.tcjp.ass"),
                new(2,"zh","中文字幕","ass","Series - 01.chs.ass"),
                new(3,"zh","中文字幕","ass","Series - 01.SCJP.ass"))==3,"filename refines mpv's generic language");
            Check(Pick(new(1,"zh","繁體中文","ass",""),new(2,"zh","简体中文","ass",""))==2,
                "embedded Chinese title disambiguates generic language");
            Check(Pick(new(1,"zh","","ass",Path.Combine("字幕","繁日","Series - 01.ass")),simplified,
                new(3,"zh","","ass",Path.Combine("字幕","简日","Series - 01.ass")))==3,
                "infer bilingual language from the parent directory of an untagged file");
            Check(Pick(dual with {Forced=true},simplified)==2,"full subtitles beat forced signs");
            Check(Pick(Side(3,"scjp.signs"),simplified)==2,"full subtitles beat signs-only filenames");
            Check(MpvTrack.Pick([dual,simplified,traditional],traditional.Identity,false)==traditional,
                "manual subtitle wins over default");
            var changed=traditional with {Id=7,File="Series - 04.tcjp.ass",Title="Series - 04.tcjp.ass"};
            Check(MpvTrack.Pick([dual,simplified,changed],traditional.Identity,false)==changed,
                "manual language survives changed track ids and episode filenames");
            Check(MpvTrack.Pick([new(1,"eng","","aac",""),new(2,"jpn","","aac","")],"",true)?.Id==2,
                "subtitle priority does not change audio choice");
            Check(MpvTrack.Pick([new(1,"","英语配音","aac",""),new(2,"","日语原声","aac","")],"",true)?.Id==2,
                "preserve title-only Japanese audio");
        }
        finally{root.Delete(recursive:true);}
        foreach(var failure in failures)Console.Error.WriteLine("FAIL "+failure);
        Console.WriteLine($"Subtitle matching and selection: {count-failures.Count}/{count} passed");
        return failures.Count==0?0:1;
    }
}
