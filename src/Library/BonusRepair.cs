using System.IO;
using System.Text.RegularExpressions;

namespace AnimeDesk;

public partial class LibraryState
{
    public bool BonusLayoutReviewed {get;set;}
}

public sealed partial class Store
{
    // The ZIP is a snapshot of the still untouched database, including its assets.
    public LibraryState LoadForStartup(out bool deferred)
    {
        deferred=false;
        var state=Load();
        if(state.BonusLayoutReviewed)return state;
        try{
            int changes=LibraryScanner.RepairLegacyExtras(state);
            state.BonusLayoutReviewed=true;
            if(changes>0){
                Backup(Path.Combine(root,"backups",$"YumeCream-before-extras-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.zip"),beforeExtras:true);
                Save(state);
            }
            return state;
        }catch(Exception){
            // A failed backup/transaction must never leave a partially changed live model.
            deferred=true;
            return Load();
        }
    }
}

public static partial class LibraryScanner
{
    static readonly Regex LegacyAudio=new(@"^(FLAC|AAC|AC3|DTS|OPUS)x[0-9]{1,2}$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

    static bool Untouched(Season s)=>s.Series==s.Name&&s.BangumiId==0&&s.Number>0&&
        !s.Favorite&&!s.Manual&&s.Status=="未标记"&&s.Rating==0&&s.Round==1&&s.AutoStartSeconds==null&&
        s.Summary==""&&s.Cover==""&&s.Background==""&&s.Year==0&&s.Total==0&&!s.Finished&&s.Score==0&&
        s.Review==""&&s.Draft==""&&!s.DraftActive&&s.ReviewUtc==default&&
        s.Aliases.Count+s.Genres.Count+s.Tags.Count+s.Collections.Count+s.Locked.Count==0&&s.Episodes.Count>0&&
        s.Episodes.All(e=>!e.Watched&&e.Name==""&&e.PreferredFileId==""&&e.DetachedVersions is not {Count:>0}&&e.Files.Count==1&&
            e.Files[0] is {Pending:false,Reason:"",Problem:"",Duration:0,Position:0,Played.Count:0,EndedNaturally:false} f&&
            f.UpdatedUtc==default&&f.Path!=""&&f.Fingerprint!="");

    // Match only known signatures from the previous importer. Never move an entire
    // OVA season just because its name ends in "OVA".
    static bool ExpectedKind(string name,string kind)=>name switch {
        "MENU"=>kind is "菜单" or "OVA 菜单",
        "TOKUTEN" or "特典映像" or "映像特典"=>kind=="特典",
        "MMR"=>kind=="MMR",
        _ when LegacyAudio.IsMatch(name)=>kind=="OVA",
        _=>name.EndsWith(" OVA",StringComparison.Ordinal)&&kind is "OVA NCOP" or "OVA NCED"
    };

    internal static int RepairLegacyExtras(LibraryState state)
    {
        if(state.Roots.Count==0||state.Seasons.Count<2)return 0;
        var reserved=state.History.Select(h=>h.SeasonId).Concat(state.Captures.Select(c=>c.SeasonId))
            .Concat(state.FolderRules.Select(r=>r.SeasonId)).Append(state.Prefs.HeroId).ToHashSet();
        var bound=state.FolderRules.Select(r=>r.Folder).ToHashSet(Paths);
        var ignored=state.IgnoredPaths.ToHashSet(Paths);
        var roots=state.Roots.Where(Path.IsPathFullyQualified).Select(Canonical).ToArray();
        int changes=0;
        foreach(var s in state.Seasons.ToArray()){
            string name=s.Series.ToUpperInvariant();
            if(name is not ("MENU" or "TOKUTEN" or "特典映像" or "映像特典" or "MMR")&&
                !LegacyAudio.IsMatch(name)&&!name.EndsWith(" OVA",StringComparison.Ordinal))continue;
            if(reserved.Contains(s.Id)||!Untouched(s))continue;
            var plan=new List<(Episode Episode,ParsedName Parsed)>();
            Season? target=null;
            foreach(var e in s.Episodes){
                var path=e.Files[0].Path;
                if(!Path.IsPathFullyQualified(path)||ignored.Contains(path)||!roots.Any(r=>Under(path,r)))break;
                var dir=Path.GetDirectoryName(path);
                if(string.IsNullOrEmpty(dir)||bound.Contains(dir))break;
                var parsed=MediaNames.Parse(path);
                if(parsed.Ambiguous||!ExpectedKind(name,parsed.Kind)||parsed.Season!=s.Number)break;
                if(name=="MENU"&&(!Paths.Equals(Path.GetFileName(dir),"menu")||!MediaNames.IsNonEpisodeAsset(path)))break;
                // Require an unambiguous same-import match with regular video in
                // the same package, not merely a matching title elsewhere.
                if(target==null){
                    var matches=state.Seasons.Where(t=>t!=s&&MatchesKey(t,parsed.Title,parsed.Season)).Take(2).ToArray();
                    if(matches.Length!=1||(matches[0].AddedUtc-s.AddedUtc).Duration()>TimeSpan.FromSeconds(2))break;
                    target=matches[0];
                }
                if(!MatchesKey(target,parsed.Title,parsed.Season)||
                   !target.Episodes.Any(x=>x.Kind=="正片"&&x.Files.Any(f=>!f.Pending&&
                       (Paths.Equals(Path.GetDirectoryName(f.Path),dir)||Paths.Equals(Path.GetDirectoryName(f.Path),Path.GetDirectoryName(dir))))))break;
                if(target.Episodes.Any(x=>x.Kind==parsed.Kind&&x.Number==parsed.Number)||
                   plan.Any(x=>x.Parsed.Kind==parsed.Kind&&x.Parsed.Number==parsed.Number))break;
                plan.Add((e,parsed));
            }
            if(plan.Count!=s.Episodes.Count||target==null)continue;
            if(name!="MENU")foreach(var (episode,parsed) in plan){
                episode.Kind=parsed.Kind;
                episode.Number=parsed.Number;
                target.Episodes.Add(episode);
            }
            state.Seasons.Remove(s);
            changes++;
        }
        return changes;
    }
}
