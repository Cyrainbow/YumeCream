using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AnimeDesk;

internal sealed record SeasonSuggestion(Season Previous,Season Next,int? ProposedNumber,bool FromBangumi,string Reason)
{
    // A backup or a metadata refresh can finish while the confirmation window is open.
    internal readonly (string,string,int,int,string,string,int,int) Seen=
        (Previous.Series,Previous.Name,Previous.Number,Previous.BangumiId,Next.Series,Next.Name,Next.Number,Next.BangumiId);
}

// Reading a shelf never changes it. The only write is an explicit decision for one season.
internal static class SeasonLinks
{
    static readonly Regex Extra = new(
        @"(?i)剧场版|劇場版|映画|[总總総]集[篇编編]|番外|特别篇|特別篇|特典|外传|外傳|外伝|短篇|前篇|后篇|後篇|前編|後編|(?:^|[^a-z])(?:movie|ova|oad|ona special|specials?|sp|recap|part\s*\d+)(?:$|[^a-z])",
        RegexOptions.CultureInvariant);
    static readonly Regex Tail = new(
        @"(?i)(?:[ \-_.:]+|(?<=[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}]))(?<tail>second[ ._-]+season|third[ ._-]+season|fourth[ ._-]+season|after[ ._-]+story|next|returns|iii|ii|iv|vi|vii|viii|ix|[a-z]|续篇?|続編?|續篇?|续章|續章)$",
        RegexOptions.CultureInvariant);
    static string Key(string value)=>string.Concat(value.Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit)).ToUpperInvariant();
    static string Series(Season s)=>string.IsNullOrWhiteSpace(s.Series)?s.Name:s.Series;
    static bool Bound(Season s)=>s.BangumiId>0 && s.Metadata.Id==s.BangumiId;

    static (string Root,int? Ordinal) Title(string name)
    {
        var text=name.Trim().Normalize(NormalizationForm.FormKC);
        var tail=Tail.Match(text);
        if(!tail.Success)return ("",null);
        var root=Key(text[..tail.Index]);
        if(root.Length<3 || root.All(char.IsDigit))return ("",null);
        return (root,Key(tail.Groups["tail"].Value) switch {
            "II" or "SECONDSEASON"=>2,"III" or "THIRDSEASON"=>3,"IV" or "FOURTHSEASON"=>4,
            "VI"=>6,"VII"=>7,"VIII"=>8,"IX"=>9,_=>(int?)null});
    }

    static bool Eligible(Season s)
    {
        if(s.Number<=0 || string.IsNullOrWhiteSpace(Series(s)) || Extra.IsMatch(s.Name) || Extra.IsMatch(Series(s)))return false;
        if(s.Episodes.Count!=0 && !s.Episodes.Any(BgmMerge.MainEpisode))return false;
        if(s.BangumiId<=0)return true;
        return Bound(s) && Episodic(s.Metadata);
    }
    internal static bool Episodic(BangumiSnapshot data)=>data.Platform.ToUpperInvariant() is ("TV" or "WEB" or "ONA" or "") &&
        !Extra.IsMatch(data.Name) && !Extra.IsMatch(data.Original);
    static bool IsPrequel(string relation)=>relation is "前传" or "前傳" or "前作";
    static bool IsSequel(string relation)=>relation is "续集" or "續集" or "续篇" or "續篇" or "续作" or "續作";
    static IEnumerable<int> Related(Season s,bool prequel)=>!Bound(s)?[]:
        s.Metadata.Related.Where(x=>x.Animation && x.Id>0 && (prequel?IsPrequel(x.Type):IsSequel(x.Type))).Select(x=>x.Id).Distinct();
    static bool Chronological(BangumiSnapshot a,BangumiSnapshot b)=>
        DateOnly.TryParseExact(a.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var first) &&
        DateOnly.TryParseExact(b.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var second) && first<second;

    static bool SharedTitle(Season a,Season b)
    {
        bool Same(string x,string y)
        {
            var k=Key(x);
            var root=Title(y).Root;
            return k.Length>=3 && (k==Key(y) || k==root || root.Length>0 && Title(x).Root==root);
        }
        return Same(Series(a),Series(b)) || Same(a.Metadata.Name,b.Metadata.Name) ||
            Same(a.Metadata.Original,b.Metadata.Original);
    }

    // Even a unique text match can be the wrong season. A conflicting direct
    // relation requires manual matching, never replacement during a batch.
    public static bool AllowsAutomatic(LibraryState state,Season season,BangumiSnapshot candidate)
    {
        if(season.IsReviewOwner)return false;
        if(season.SeasonDecision is not {Grouped:true} choice)return true;
        if(!Episodic(candidate))return false;
        var a=state.Seasons.FirstOrDefault(x=>x.Id==choice.PreviousId);
        if(a?.IsReviewOwner==true)return false;
        if(a==null || !Bound(a))return true;
        if(a.BangumiId==candidate.Id || Related(a,true).Contains(candidate.Id))return false;
        var forward=Related(a,false).ToArray();
        var back=candidate.Related.Where(x=>x.Animation && x.Id>0 && IsPrequel(x.Type)).Select(x=>x.Id).Distinct().ToArray();
        return (forward.Length==0 || forward.SequenceEqual([candidate.Id])) &&
            (back.Length==0 || back.SequenceEqual([a.BangumiId])) && (forward.Length>0 || back.Length>0);
    }

    // A lookup hint is not permission to assign a season or even to bind an ID.
    internal sealed record Sequel(Season Previous,int PreviousId,BgmLink Link);
    public static BgmLink? LookupHint(LibraryState state,Season season)=>Candidate(state,season)?.Link;

    internal static string Suffix(string name)
    {
        var root=Title(name).Root;
        return root==""?"":Key(name)[root.Length..];
    }

    // Only look at already bound, direct predecessors. Do not crawl the
    // relationship graph or depend on the order of the local episodes.
    internal static Sequel? Candidate(LibraryState state,Season season)
    {
        if(season.BangumiId!=0||season.IsReviewOwner||season.SeasonDecision is {Grouped:false}||
           season.Locked.Contains(nameof(Season.Series))||season.Locked.Contains(nameof(Season.Number)))return null;
        var title=season.SeasonDecision?.Series??Series(season);
        var (root,ordinal)=Title(title);
        if(root==""||!Eligible(season))return null;
        var local=Key(title);
        Sequel? result=null;
        foreach(var prior in state.Seasons){
            if(prior==season||prior.IsReviewOwner)continue;
            if(Key(prior.SeasonDecision?.Series??Series(prior))==local)return null;
            if(!Bound(prior)||!Eligible(prior)||season.SeasonDecision is {} d&&d.PreviousId!=prior.Id)continue;
            var link=SequelHint(prior,season);
            if(link==null)continue;
            int priorNumber=prior.Number>1?prior.Number:Title(Series(prior)).Ordinal??prior.Number;
            if(result!=null||prior.BangumiId==link.Id||Related(prior,true).Contains(link.Id)||
                ordinal.HasValue&&ordinal!=priorNumber+1||season.Number>1&&season.Number!=priorNumber+1)return null;
            result=new(prior,prior.BangumiId,link);
        }
        if(result==null||state.Seasons.Any(s=>!s.IsReviewOwner&&
            (s.BangumiId==result.Link.Id||s!=result.Previous&&s.BangumiId==result.PreviousId)))return null;
        return result;
    }

    internal static bool Verified(Season season,Sequel suggestion,BangumiSnapshot data)
    {
        var previous=suggestion.Previous.Metadata;
        if(data.Id!=suggestion.Link.Id||previous.Id!=suggestion.PreviousId||
           previous.Platform==""||data.Platform==""||!Episodic(data)||!Chronological(previous,data)||
           data.Total<=0||season.Total>0&&season.Total!=data.Total||season.Year>0&&season.Year!=data.Year||
           season.Episodes.Any(ep=>BgmMerge.MainEpisode(ep)&&ep.Number>data.Total))return false;
        var back=data.Related.Where(x=>x.Animation&&x.Id>0&&IsPrequel(x.Type)).Select(x=>x.Id).Distinct();
        if(!back.SequenceEqual([previous.Id])||data.Related.Any(x=>x.Animation&&IsSequel(x.Type)&&x.Id==previous.Id))return false;
        var suffix=Suffix(season.SeasonDecision?.Series??Series(season));
        // A translated label cannot override a different original release.
        return SameRelease(suggestion.Previous,suffix,data.Name)&&
            (data.Original==""||SameRelease(suggestion.Previous,suffix,data.Original));
    }

    static IEnumerable<string> Titles(Season s)
    {
        yield return Key(Series(s));
        if(!Bound(s))yield break;
        yield return Key(s.Metadata.Name);
        yield return Key(s.Metadata.Original);
    }

    static BgmLink? SequelHint(Season previous,Season season)
    {
        var links=previous.Metadata.Related.Where(x=>x.Id>0 && x.Animation && IsSequel(x.Type)).DistinctBy(x=>x.Id).Take(2).ToArray();
        if(links.Length!=1 || Extra.IsMatch(links[0].Name))return null;
        var name=season.SeasonDecision?.Series??Series(season);
        var local=Key(name);
        var basis=Title(name).Root;
        if(basis=="" || !(Titles(previous).Contains(basis)||Title(Series(previous)).Root==basis||
            previous.Metadata.Aliases.Any(t=>Key(t)==basis)))return null;
        var suffix=local[basis.Length..];
        return SameRelease(previous,suffix,links[0].Name)?links[0]:null;
    }

    static bool SameRelease(Season previous,string suffix,string name)
    {
        var remote=Key(name);
        return new[]{previous.Metadata.Name,previous.Metadata.Original}.Any(t=>
            Key(t).Length>=3 && (Key(t)+suffix==remote || Title(t).Root is {Length:>=3} root&&root+suffix==remote));
    }

    public static List<SeasonSuggestion> Find(LibraryState state)
    {
        var result=new List<SeasonSuggestion>();
        if(state.Seasons.Count<2)return result;
        var real=state.Seasons.Where(s=>!s.IsReviewOwner).ToList();
        var items=real.Where(Eligible).ToList();
        var groups=real.ToLookup(s=>Key(Series(s)));
        var bases=items.Where(s=>s.Number==1).SelectMany(s=>Titles(s).Distinct().Select(key=>(key,s))).ToLookup(x=>x.key,x=>x.s);
        var ids=real.Where(s=>s.BangumiId>0).ToLookup(s=>s.BangumiId);
        var nextById=items.SelectMany(a=>Related(a,false).Select(id=>(a,id))).ToLookup(x=>x.id,x=>x.a);
        var possible=items.Where(s=>s.Number==1 && s.SeasonDecision==null
            && groups[Key(Series(s))].Count()==1 && !s.Locked.Contains(nameof(s.Series)) && !s.Locked.Contains(nameof(s.Number))).ToList();
        var tails=possible.ToDictionary(s=>s,s=>Title(Series(s)));
        var counts=tails.Values.ToLookup(x=>x.Root);
        var usable=items.ToHashSet();
        foreach(var b in possible)
        {
            var (root,ordinal)=tails[b];
            Season? a=null;
            bool linked=false;
            int? number=null;
            string reason;
            if(Bound(b))
            {
                if(ids[b.BangumiId].Count()!=1)continue;
                var incoming=Related(b,true).Concat(nextById[b.BangumiId].Select(x=>x.BangumiId)).Distinct().Take(2).ToArray();
                if(incoming.Length>1)continue;
                if(incoming.Length==1){
                    if(ids[incoming[0]].Count()!=1)continue;
                    a=ids[incoming[0]].First();
                    if(!usable.Contains(a) || a==b || Related(a,true).Contains(b.BangumiId) || Related(b,false).Contains(a.BangumiId))continue;
                    linked=true;
                }
            }
            if(linked && a!=null)
            {
                var direct=Related(a,false).SequenceEqual([b.BangumiId]) && Related(b,true).SequenceEqual([a.BangumiId]);
                var known=a.Number>1 || !Related(a,true).Any() && !nextById[a.BangumiId].Any() && Title(Series(a)).Root=="";
                if(!SharedTitle(a,b))reason="Bangumi 显示前后作关联，片名不同，请手动填写季号。";
                else if(!direct || !known || !Chronological(a.Metadata,b.Metadata) || a.Metadata.Platform=="" || b.Metadata.Platform=="" ||
                    a.Number>=99 || (ordinal!=null && ordinal!=a.Number+1))
                    reason="Bangumi 有前后作关联，季序尚不明确。请核对前作并填写季号。";
                else{
                    number=a.Number+1;
                    reason="Bangumi 双向标注了前传和续集，片名与播出顺序相符。请核对季号。";
                }
            }
            else
            {
                // Only an entire existing title may be the base. Never use a common franchise prefix.
                if(root=="")continue;
                var anchors=bases[root].Take(2).ToArray();
                if(anchors.Length!=1)continue;
                a=anchors[0];
                if(Bound(a) && Bound(b) || a==b || a.Year>0 && b.Year>0 && a.Year>b.Year)continue;
                var family=groups[Key(Series(a))];
                number=ordinal;
                if(number==null && counts[root].Count()==1 && family.Count()==1 && !Related(a,true).Any())number=2;
                reason=ordinal!=null?"片名含季序标记，请核对系列和季号。":
                    number==null?"片名相近，后缀不能确定季序。请手动填写季号。":"仅片名相近，暂按下一季预填。请核对季号。";
                if(!Bound(b) && family.Any(x=>Related(x,false).Any())){
                    var matches=family.Where(x=>Bound(x) && usable.Contains(x) && ids[x.BangumiId].Count()==1 &&
                        SequelHint(x,b) is {} hint && !ids.Contains(hint.Id)).Take(2).ToArray();
                    if(matches.Length==1){
                        a=matches[0];
                        linked=true;
                        if(a.Number>1 && a.Number<99 && (ordinal==null || ordinal==a.Number+1))number=a.Number+1;
                        reason="片名后缀与前作列出的续集一致，后作资料仍待匹配。";
                    }else{
                        number=null;
                        reason="片名相近，但无法核对前作列出的续集。请手动填写季号。";
                    }
                }
            }
            var previous=groups[Key(Series(a))];
            if(Key(Series(a))==Key(Series(b)) || previous.Count(s=>s.Number==a.Number)!=1)continue;
            if(number!=null && previous.Any(s=>s.Number==number)){
                number=null;
                reason="建议的季号已有档案。请核对系列，已有季度不会被覆盖。";
            }
            result.Add(new(a,b,number,linked,reason));
        }
        // Resolve a chain from its beginning. Recalculate successors after every decision.
        var waiting=result.Select(x=>x.Next).ToHashSet();
        return result.Where(x=>!waiting.Contains(x.Previous)).OrderByDescending(x=>x.ProposedNumber.HasValue)
            .ThenByDescending(x=>x.FromBangumi).ThenBy(x=>x.ProposedNumber).ToList();
    }

    public static bool Occupied(LibraryState state,Season s,string series,int number)=>
        SeasonIdentity.Occupied(state,s,series,number);

    public static string Decide(LibraryState state,SeasonSuggestion suggestion,int? number,Action save)
    {
        var b=suggestion.Next;
        var a=suggestion.Previous;
        if(!Find(state).Contains(suggestion))return "档案已变化，请重新打开季度建议。";
        if(number.HasValue){
            if(number<=a.Number || number>99)return $"请填写大于 {a.Number} 且不超过 99 的季号。";
            if(Occupied(state,b,Series(a),number.Value))return "该季号已有档案，请核对后再试。";
        }
        return Change(b,save,()=>{
            b.SeasonDecision=new(a.Id,b.Series,b.Number,number.HasValue);
            if(number.HasValue){
                // A confirmed wishlist entry also needs a key for its very first import.
                b.ImportSource??=new(Series(b),b.Number);
                b.Series=Series(a);
                b.Number=number.Value;
            }
        });
    }

    public static string Undo(LibraryState state,Season s,Action save)
    {
        if(!state.Seasons.Contains(s) || s.SeasonDecision is not {} choice)return "档案已变化，请重新打开。";
        if(choice.Grouped && state.Seasons.Any(x=>x.SeasonDecision is {Grouped:true} d && d.PreviousId==s.Id))
            return "后续季度仍依赖这一季。请先还原后续季度。";
        if(choice.Grouped && Occupied(state,s,choice.Series,choice.Number))return "原季号已有档案，请先核对。";
        return Change(s,save,()=>{
            if(choice.Grouped){s.Series=choice.Series;s.Number=choice.Number;}
            s.SeasonDecision=null;
        });
    }

    static string Change(Season s,Action save,Action change)
    {
        var before=(s.Series,s.Number,s.ImportSource,s.SeasonDecision);
        try{change();save();return "";}
        catch{
            (s.Series,s.Number,s.ImportSource,s.SeasonDecision)=before;
            return "未能保存，已还原本次修改。请检查磁盘空间和权限。";
        }
    }
}
