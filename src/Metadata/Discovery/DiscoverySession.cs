namespace AnimeDesk;

// One session per discovery page. Only displayed results advance the cursor.
// Re-selecting the same key still invalidates any earlier fetch and its covers.
internal sealed class DiscoverySession(MetadataJobs jobs,BangumiCatalog catalog,Func<Settings> preferences,
    Func<IReadOnlyList<Season>> seasons,Func<BangumiSnapshot,bool> hasCover) : IDisposable
{
    const int PageSize=24, MaxCovers=36;
    readonly MetadataRequest request=new(jobs);
    readonly Settings profile=preferences();
    bool disposed;
    bool Current=>!disposed&&profile==preferences();
    DiscoveryQuery view=new("当季新番",0,"",DateTime.Today.Year.ToString(),"",0);
    internal sealed record Card(BangumiSnapshot Item,string Status);
    internal IReadOnlyList<Card> Cards {get;private set;}=[];
    internal string Selected=>view.Category;
    internal string Year=>view.Year;
    internal int Period=>view.Period;
    internal int Weekday {get;private set;}=((int)DateTime.Today.DayOfWeek+6)%7;
    internal bool Following {get;private set;}
    internal bool CanLoad=>Current&&!profile.Offline&&!jobs.Busy;
    internal bool Active=>request.Active&&jobs.Busy;
    internal bool HasPrevious=>view.Offset>0&&!profile.Offline;
    internal bool HasNext=>Selected!="放送日历"&&Cards.Count>=PageSize&&!profile.Offline;
    internal DateTime? UpdatedUtc {get;private set;}
    internal string Message {get;private set;}="";
    internal event Action<bool>? SelectionChanged;
    internal event Action? BoardChanged;
    internal event Action? CoversChanged;
    internal event Action? MessageChanged;

    void Say(string text)
    {
        if(!Current)return;
        Message=text;
        MessageChanged?.Invoke();
    }

    void Show(BgmBoard? board)
    {
        UpdatedUtc=board?.UpdatedUtc;
        Cards=board==null?[]:Visible(board).ToArray();
        BoardChanged?.Invoke();
    }

    IEnumerable<Card> Visible(BgmBoard board)
    {
        var local=seasons().Where(s=>s.BangumiId>0&&!s.IsReviewOwner).ToLookup(s=>s.BangumiId,s=>s.Status);
        foreach(var item in board.Items)
        {
            var status=local[item.Id];
            if(Selected=="放送日历"&&(item.Weekday!="星期"+"一二三四五六日"[Weekday]||Following&&!status.Contains("在看")))continue;
            yield return new(item,status.FirstOrDefault()??"");
        }
    }

    internal void Select(string category,int? period=null,int? weekday=null,bool? following=null)
    {
        if(!Current)return;
        request.Cancel();
        bool changed=category!=Selected;
        Weekday=weekday??Weekday;
        Following=following??Following;
        view=view with{Category=category,Period=period??Period,Offset=changed||period!=null?0:view.Offset};
        SelectionChanged?.Invoke(changed);
        ShowCached();
    }

    void ShowCached()
    {
        Show(view.Cached(catalog));
        string hint=profile.Offline?(UpdatedUtc==null?"当前离线，这里还没有保存的资料。":"当前离线，正在显示已保存的资料。"):
            UpdatedUtc==null?"目前没有缓存，可点击「联网刷新」加载 Bangumi 公开资料。":"";
        Say(hint+(Selected=="高评分"?" 按评分排序，至少 100 人参与评分。":""));
    }

    internal void EditSearch(string title)
    {
        if(!Current||view.Title==title.Trim())return;
        view=view with{Title=title.Trim()};
        if(Selected=="搜索")ResetInput();
    }

    internal void EditFilter(string year,string tag)
    {
        if(!Current||view.Year==year.Trim()&&view.Tag==tag.Trim())return;
        view=view with{Year=year.Trim(),Tag=tag.Trim()};
        if(Selected=="分类")ResetInput();
    }

    void ResetInput()
    {
        request.Cancel();
        view=view with{Offset=0};
        if(profile.Offline&&Selected=="分类")ShowCached();
        else{Show(null);Say("");}
    }

    internal Task SearchAsync()
    {
        if(!CanLoad)Say(profile.Offline?"当前离线，可在网络设置中切换。":"资料正在更新，请稍后再试。");
        else if(view.Title=="")Say("请先输入片名。");
        else
        {
            if(Selected!="搜索")Select("搜索");
            return RefreshAsync(first:true);
        }
        return Task.CompletedTask;
    }

    internal Task RefreshAsync(int direction=0,bool first=false)
    {
        var target=view with{Offset=first?0:Math.Max(0,view.Offset+PageSize*direction)};
        if(!CanLoad)Say(profile.Offline?"当前为完全离线，可以在网络设置中切换。":"资料正在更新，请稍后再试。");
        else if(target.Error() is {Length:>0} error)Say(error);
        else
        {
            if(UpdatedUtc==null&&target.Cached(catalog) is {} cached)Show(cached);
            Say("正在更新，已保存的资料仍可浏览。");
            return request.RunAsync(ct=>LoadAsync(target,ct),m=>Say(m+(UpdatedUtc!=null?" 正在显示已保存的内容。":"")));
        }
        return Task.CompletedTask;
    }

    void VerifyPage(CancellationToken ct)
    {
        if(!Current||profile.Offline)request.Cancel();
        ct.ThrowIfCancellationRequested();
    }

    async Task<string> LoadAsync(DiscoveryQuery target,CancellationToken ct)
    {
        var fresh=await target.FetchAsync(catalog,ct);
        VerifyPage(ct);
        if(target.Category=="放送日历"){
            jobs.NotifyCalendar(fresh);
            VerifyPage(ct);
        }
        view=view with{Offset=target.Offset};
        Show(fresh);
        Say(Cards.Count>0?"正在缓存封面…":"");
        var visible=Cards;
        await jobs.LoadThumbs(visible.Take(MaxCovers).Select(x=>x.Item),ct,()=>{
            VerifyPage(ct);
            CoversChanged?.Invoke();
        });
        VerifyPage(ct);
        Say(visible.Any(c=>c.Item.Cover!=""&&!hasCover(c.Item))?"部分封面暂未保存，番剧资料仍可浏览。":"");
        return "";
    }

    internal void Cancel()
    {
        if(!Active)return;
        request.Cancel();
        Say("已停止，完成的内容已保留。");
    }

    public void Dispose()
    {
        disposed=true;
        request.Dispose();
    }
}
