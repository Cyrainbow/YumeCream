namespace AnimeDesk;

// Immutable request parameters. A keyword search uses the catalog's in-memory
// cache only. Board keys must also read caches written by earlier releases.
internal sealed record DiscoveryQuery(string Category,int Offset,string Title,string Year,string Tag,int Period)
{
    string Key=>Category switch{
        "当季新番" when Offset==0=>MetadataJobs.CurrentKey,
        "当季新番"=>MetadataJobs.CurrentKey+"-"+Offset,
        "放送日历"=>"calendar",
        "分类"=>$"filter-{Year}-{Period}-{Tag}-{Offset}",
        _=>Category+"-"+Offset
    };

    internal BgmBoard? Cached(BangumiCatalog catalog)=>Category=="搜索"?null:catalog.Cached(Key);

    internal string Error()
    {
        if(Category=="搜索"&&Title=="")return "先输入想找的番剧名称。";
        if(Category=="搜索"&&BgmMerge.LocalReference(Title)||Category=="分类"&&BgmMerge.LocalReference(Tag))
            return "请只输入片名或标签，不要输入路径或文件名。";
        if(Category=="分类"&&Year!=""&&(!int.TryParse(Year,out int y)||y<1900||y>DateTime.Today.Year+8))
            return "年份请填写四位数字，也可以留空。";
        return "";
    }

    internal async Task<BgmBoard> FetchAsync(BangumiCatalog catalog,CancellationToken ct)
    {
        var (year,quarter)=MetadataJobs.Quarter;
        return Category switch{
            "搜索"=>new BgmBoard(DateTime.UtcNow,await catalog.SearchAsync(Title,ct,offset:Offset)),
            "排行榜"=>await catalog.BoardAsync(Key,ct,"rank",offset:Offset),
            "高评分"=>await catalog.BoardAsync(Key,ct,"score",offset:Offset),
            "放送日历"=>await catalog.BoardAsync(Key,ct),
            "分类"=>await catalog.BoardAsync(Key,ct,"heat",Year==""?0:int.Parse(Year),Period,Tag,Offset),
            _=>await catalog.BoardAsync(Key,ct,"heat",year,quarter,offset:Offset)
        };
    }
}
