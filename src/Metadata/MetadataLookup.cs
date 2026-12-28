using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace AnimeDesk;

// A lookup never writes a season. The caller owns the job, the catalog owns
// transport, and the selected evidence must still hold when the writer runs.
internal sealed class MetadataLookup(LibraryState state,
    Func<string,CancellationToken,Task<List<BangumiSnapshot>>> search,
    Func<int,CancellationToken,bool,Task<BangumiSnapshot>> load)
{
    internal sealed record Choice(int Id,string Title,SeasonLinks.Sequel? Relation);
    internal sealed record Results(List<BangumiSnapshot> Items,Choice? Selected);
    int additionalQueries=8;

    // Resolve base titles first. Only then rank the remaining local releases
    // by direct evidence, without issuing discovery requests or revisiting rows.
    internal IEnumerable<MetadataTarget> InOrder(MetadataTarget[] targets)
    {
        var batches=targets.ToLookup(t=>t.BangumiId>0?0:
            t.Decision is {Grouped:true}||SeasonLinks.Suffix(t.Series==""?t.Name:t.Series)!=""?2:1);
        foreach(var target in batches[0])yield return target;
        foreach(var target in batches[1])yield return target;
        foreach(var target in batches[2].OrderByDescending(t=>SeasonLinks.Candidate(state,t.Season)!=null))
            yield return target;
    }

    // Only approved release titles participate. Never substitute a user note,
    // an old import identity, or a base title that dropped the release suffix.
    static IEnumerable<string> Titles(Season s,string title)
    {
        yield return title;
        if(s.SeasonDecision!=null||s.Locked.Contains(nameof(s.Series))||
           s.ImportSource is {} imported&&(imported.Series!=s.Series||imported.Number!=s.Number))yield break;
        var suffix=SeasonLinks.Suffix(title);
        IEnumerable<string> aliases=s.Locked.Contains(nameof(s.Aliases))?[]:s.Aliases;
        if(!s.Locked.Contains(nameof(s.Name)))aliases=aliases.Prepend(s.Name);
        var seen=new HashSet<string>{BangumiCatalog.QueryKey(title)};
        foreach(var text in aliases){
            if(string.IsNullOrWhiteSpace(text))continue;
            var alt=BgmMerge.SafeTitle(text);
            if(alt.Count(char.IsLetterOrDigit)<2||!alt.Any(char.IsLetter)||Regex.IsMatch(alt,@"\.[a-zA-Z][a-zA-Z0-9]{1,9}$")||
                !seen.Add(BangumiCatalog.QueryKey(alt)))continue;
            if(SeasonLinks.Suffix(alt)==suffix)yield return alt;
        }
    }

    static bool Compatible(Season season,string suffix,BangumiSnapshot data)
    {
        if(!SeasonLinks.Episodic(data)||season.Total>0&&data.Total>0&&season.Total!=data.Total||
           season.Year>0&&data.Year>0&&season.Year!=data.Year)return false;
        // A bare matching alias cannot overrule contradictory release labels.
        bool Different(string text)=>SeasonLinks.Suffix(text) is {Length:>0} label&&label!=suffix;
        return suffix==""||!Different(data.Name)&&!Different(data.Original);
    }

    Choice? Select(Season s,string[] titles,List<BangumiSnapshot> items,out bool noMatch)
    {
        noMatch=false;
        var link=SeasonLinks.Candidate(state,s);
        var suffix=SeasonLinks.Suffix(titles[0]);
        var valid=items.Where(x=>Compatible(s,suffix,x)).ToList();
        int id=0;
        string exact="";
        foreach(var title in titles){
            var ids=BgmMerge.ExactIds(s,title,valid);
            if(ids.Length==0)continue;
            if(ids.Length>1||id!=0&&id!=ids[0])return null;
            if(id==0){id=ids[0];exact=title;}
        }
        if(link!=null){
            if(id!=0&&link.Link.Id!=id||items.Any(x=>x.Id==link.Link.Id&&!valid.Contains(x)))return null;
            id=link.Link.Id;
        }
        if(id==0){noMatch=true;return null;}
        if(state.Seasons.Any(x=>x!=s&&!x.IsReviewOwner&&x.BangumiId==id))return null;
        return new(id,exact,link);
    }

    internal bool Verify(Season s,Results result,BangumiSnapshot data)
    {
        var title=BgmMerge.BatchQuery(s);
        if(result.Selected is not {} choice||choice.Id!=data.Id||!Compatible(s,SeasonLinks.Suffix(title),data)||
            !SeasonLinks.AllowsAutomatic(state,s,data))return false;
        if(title==""||Select(s,Titles(s,title).Take(4).ToArray(),result.Items,out _)!=choice)return false;
        return choice.Relation is {} relation?SeasonLinks.Verified(s,relation,data):
            BgmMerge.ExactIds(s,choice.Title,[data]).SequenceEqual([choice.Id]);
    }

    internal async Task<Results> ResolveAsync(Season s,CancellationToken ct,Action checkActive)
    {
        var primary=BgmMerge.BatchQuery(s);
        if(primary=="")return new([],null);
        var titles=Titles(s,primary).Take(4).ToArray();
        var target=MetadataTarget.Capture(s);
        var items=await search(primary,ct);
        checkActive();
        if(!target.Current(state))return new([],null);
        var choice=Select(s,titles,items,out bool missing);
        if(missing&&titles.Length>1&&additionalQueries>0&&Titles(s,primary).Contains(titles[1])){
            additionalQueries--;
            var more=await search(titles[1],ct);
            checkActive();
            if(!target.Current(state))return new([],null);
            items=items.Concat(more).DistinctBy(x=>x.Id).ToList();
            choice=Select(s,titles,items,out _);
        }
        return new(items,choice);
    }

    // A custom manual query is literal. It never triggers background alias
    // searches or inserts the sequel of the title the user just replaced.
    internal async Task<Results> ManualAsync(Season s,string text,CancellationToken ct)
    {
        string term=text.Trim();
        ct.ThrowIfCancellationRequested();
        if(state.Prefs.Offline)throw new OperationCanceledException(ct);
        if(term==""||term.Length>128||BgmMerge.LocalReference(term))throw new ArgumentException("请只输入片名或 #条目编号。");
        if(term.StartsWith('#')&&int.TryParse(term.AsSpan(1),out int id)&&id>0)
            return new([await load(id,ct,false)],null);
        var items=await search(term,ct);
        ct.ThrowIfCancellationRequested();
        string primary=BgmMerge.BatchQuery(s);
        if(primary==""||BangumiCatalog.QueryKey(term)!=BangumiCatalog.QueryKey(primary))return new(items,null);
        var choice=Select(s,Titles(s,primary).Take(4).ToArray(),items,out _);
        if(choice?.Relation!=null){
            try{
                var detail=await load(choice.Id,ct,false);
                ct.ThrowIfCancellationRequested();
                if(Verify(s,new(items,choice),detail))items=[detail,..items.Where(x=>x.Id!=detail.Id)];
                else choice=null;
            }catch(HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.NotFound){choice=null;}
        }
        return new(items,choice);
    }
}
