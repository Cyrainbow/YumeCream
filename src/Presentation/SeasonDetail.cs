namespace AnimeDesk;

internal sealed class SeasonDetail
{
    internal PlaybackSummary Playback {get;}
    internal string Metadata {get;}
    internal string Summary {get;}
    internal IReadOnlyList<string> Tabs {get;}
    internal string SelectTab(string current)=>Tabs.Contains(current)?current:"剧集";

    internal SeasonDetail(Season s,bool hasCast,bool hasRelated,bool hasCaptures)
    {
        Playback=PlaybackSummary.For(s);
        var meta=new List<string>{$"第 {s.Number} 季"};
        if(s.Year>0)meta.Add(s.Year.ToString());
        meta.Add(s.Total>0?$"全 {s.Total} 集":$"本地 {SeasonQuery.CountLocal(s)} 集");
        if(s.Score>0)meta.Add($"Bangumi {s.Score:0.0}");
        if(s.Rating>0)meta.Add($"我的评分 {s.Rating}");
        Metadata=string.Join("   ·   ",meta);
        Summary=string.IsNullOrWhiteSpace(s.Summary)?s.Series==s.Name?"":s.Series:s.Summary.ReplaceLineEndings(" ");
        var tabs=new List<string>{"剧集","资料","我的评价"};
        if(hasCast)tabs.Add("角色与声优");
        if(hasRelated)tabs.Add("关联作品");
        if(hasCaptures)tabs.Add("我的截图");
        Tabs=tabs;
    }

    internal static string Caption(Season season,bool grouped)=>season.Name+
        (!grouped&&season.Number>1?$" · S{season.Number}":"");

    internal static string Initials(string name)
    {
        var title=new System.Globalization.StringInfo(name.Trim());
        return title.LengthInTextElements==0?"":title.SubstringByTextElements(0,Math.Min(title.LengthInTextElements,2));
    }
}

internal sealed class EpisodeQuery
{
    internal static System.Collections.ObjectModel.ReadOnlyCollection<string> Categories {get;}=Array.AsReadOnly(new[]{
        "正片","OVA","SP","剧场版","附加","特典","MMR","NCOP","NCED","OVA NCOP","OVA NCED","菜单","OVA 菜单","CD"});
    internal readonly record struct Item(Episode Episode,MediaFile? File,string? Heading,string Subtitle);
    internal Season[] Seasons {get;}
    internal string[] Kinds {get;}
    internal string Kind {get;}
    internal Item[] Items {get;}
    internal int[] Missing {get;}
    internal bool HasPending {get;}

    internal EpisodeQuery(IEnumerable<Season> catalog,Season season,string selected,Func<Season,int>? aired=null)
    {
        var series=SeasonQuery.Series(season);
        Seasons=catalog.Where(s=>SeasonQuery.Series(s)==series).OrderBy(x=>x.Number).ToArray();
        Kinds=season.Episodes.Select(x=>Group(x.Kind)).Distinct()
            .OrderBy(k=>k=="正片"?0:k=="附加内容"?2:1).ToArray();
        Kind=Kinds.Contains(selected)?selected:Kinds.FirstOrDefault()??"正片";
        var group=season.Episodes.Where(x=>Group(x.Kind)==Kind)
            .OrderBy(x=>Categories.IndexOf(x.Kind)).ThenBy(x=>x.Number).ToArray();
        Items=new Item[group.Length];
        for(int i=0;i<group.Length;i++){
            var e=group[i];
            var cut=PlaybackSelection.Best(e);
            var heading=Kind=="附加内容"&&(i==0||e.Kind!=group[i-1].Kind)?ExtraHeading(e.Kind):null;
            Items[i]=new(e,cut,heading,Subtitle(e,cut));
        }
        HasPending=SeasonQuery.Files(season).Any(f=>f.Pending);
        Missing=[];
        int expected=SeasonQuery.ExpectedEpisodes(season,aired);
        if(group.Length>0&&Kind=="正片"&&expected is >0 and <=5000){
            var local=SeasonQuery.CoveredNumbers(season,expected);
            Missing=Enumerable.Range(1,expected).Where(i=>!local.Contains(i)).ToArray();
        }
    }

    internal static string Label(Episode e)=>e.Kind=="正片"?$"第 {e.Number:0.##} 集":$"{e.Kind} {e.Number:0.##}";
    static string Subtitle(Episode e,MediaFile? f)=>f switch{
        null=>"未关联",
        {Problem.Length:>0}=>f.Problem,
        {Pending:true}=>"待确认",
        _ when e.Files.Count>1=>$"{e.Files.Count} 个版本",
        _ when e.Name!=""=>e.Name,
        _=>f.Resolution!=""?f.Resolution:Label(e)};
    static string Group(string type)=>type is "附加" or "特典" or "MMR" or "NCOP" or "NCED" or "OVA NCOP" or "OVA NCED" or "菜单" or "OVA 菜单" or "CD"?"附加内容":type;
    static string ExtraHeading(string type)=>type switch{
        "附加"=>"其他附加视频","MMR"=>"MMR 特典","NCOP"=>"无字幕片头","NCED"=>"无字幕片尾",
        "OVA NCOP"=>"OVA 无字幕片头","OVA NCED"=>"OVA 无字幕片尾",_=>type};
}
