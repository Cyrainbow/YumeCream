namespace AnimeDesk;

internal enum MetadataOption {Calendar,Discovery,NewFile,Airing,Finale}

// Network settings and pending-season queries are independent of the WPF
// controls. A failed preference save must never enable new network access.
internal sealed class NetworkSettingsViewModel(
    LibraryState library,string root,Action persist,Action cancel,Action<string> status)
{
    Settings P=>library.Prefs;
    internal Action? ConnectionChanged {get;set;}
    internal bool Offline=>P.Offline;
    internal string Mode=>P.Offline?"完全离线":P.ProxyMode;
    internal bool ShowProxy=>Mode=="自定义";
    internal string ProxyAddress=>P.ProxyEndpoint;
    internal int ImportMode=>P.AutoMetadata?2:P.ImportMetadata==true?1:0;
    internal string ImportDescription=>ImportMode switch{
        1=>"只补全本次导入缺少的资料。连接失败后暂停，不定时重试。",
        2=>"导入时补全，启动后还会定期检查片库里的旧资料。",
        _=>P.ImportMetadata==null?"首次导入时会询问是否开启自动补全。":"在番剧库点「补全资料」时才会更新。"
    };

    internal List<Season> Preview(bool refresh)=>Eligible()
        .Where(s=>refresh?s.BangumiId>0:BgmMerge.Missing(s,root)).ToList();

    IEnumerable<Season> Eligible()=>library.Seasons.Where(BgmMerge.BatchEligible);
    internal IEnumerable<Season> Pending()=>Eligible().Where(s=>s.NeedsMatch);

    internal (string Summary,List<Season> Pending,bool More) PendingPage(int visible)
    {
        var eligible=Eligible().ToList();
        var waiting=eligible.Where(x=>x.NeedsMatch).ToList();
        var summary=$"已匹配 {eligible.Count(x=>x.BangumiId>0)} / {eligible.Count} 季　·　待确认 {waiting.Count} 季";
        return (summary,waiting.Take(visible).ToList(),waiting.Count>visible);
    }

    bool Save(Action rollback)
    {
        try{persist();return true;}
        catch{
            rollback();
            status("暂时无法保存联网偏好，请检查磁盘空间和权限。");
            return false;
        }
    }

    internal bool ChooseMode(string mode)
    {
        if(mode==Mode)return true;
        if(mode is not ("系统" or "直连" or "自定义" or "完全离线"))return false;
        var before=(P.Offline,P.ProxyMode);
        P.Offline=mode=="完全离线";
        if(!P.Offline)P.ProxyMode=mode;
        cancel();
        // On a full disk an explicit stop still takes immediate effect.
        if(!Save(()=>{if(!P.Offline)(P.Offline,P.ProxyMode)=before;})){
            if(P.Offline&&mode=="完全离线")ConnectionChanged?.Invoke();
            return false;
        }
        ConnectionChanged?.Invoke();
        status(P.Offline?"已停止联网任务，仍可查看本地资料。":ShowProxy?"保存有效的代理地址后再连接。":"已切换连接方式。");
        return true;
    }

    internal bool ApplyProxy(string input)
    {
        if(!ShowProxy)return true;
        string value=input.Trim();
        if(!value.Contains("://"))value="http://"+value;
        if(!ProxyOptions.ValidProxy(value)){
            status("请检查代理地址和端口，不要在地址中填写密码。");
            return false;
        }
        if(P.ProxyEndpoint==value)return true;
        var before=P.ProxyEndpoint;
        cancel();
        P.ProxyEndpoint=value;
        if(!Save(()=>P.ProxyEndpoint=before))return false;
        ConnectionChanged?.Invoke();
        return true;
    }

    internal bool Enabled(MetadataOption option)=>option switch{
        MetadataOption.Calendar=>P.AutoCalendar,MetadataOption.Discovery=>P.AutoDiscovery,
        MetadataOption.NewFile=>P.NotifyLocal,MetadataOption.Airing=>P.NotifyAiring,
        MetadataOption.Finale=>P.NotifyFinale,_=>throw new ArgumentOutOfRangeException(nameof(option))
    };

    internal bool SetOption(MetadataOption option,bool on,bool automaticJob)
    {
        var before=Enabled(option);
        if(before==on)return true;
        if(on&&P.Offline&&option!=MetadataOption.NewFile)return false;
        void Set(bool value)
        {
            switch(option){
                case MetadataOption.Calendar:P.AutoCalendar=value;break;
                case MetadataOption.Discovery:P.AutoDiscovery=value;break;
                case MetadataOption.NewFile:P.NotifyLocal=value;break;
                case MetadataOption.Airing:P.NotifyAiring=value;break;
                case MetadataOption.Finale:P.NotifyFinale=value;break;
            }
        }
        Set(on);
        if(!on&&automaticJob&&option is MetadataOption.Calendar or MetadataOption.Discovery)cancel();
        return Save(()=>Set(before));
    }
}
