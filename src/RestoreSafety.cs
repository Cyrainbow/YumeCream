namespace AnimeDesk;

public sealed partial class Store
{
    // The standalone library build has no Bangumi fields. In the app, repair
    // only missing display values, keeping IDs, neighboring records and locks.
    static partial void NormalizeMetadata(Season season)
    {
        var m=season.Metadata??=new();
        m.Name??="";
        m.Original??="";
        m.Summary??="";
        m.Cover??="";
        m.Date??="";
        m.Platform??="";
        m.End??="";
        m.Weekday??="";
        m.Studio??="";
        m.Director??="";
        m.OriginalWork??="";
        m.Staff??="";
        (m.Genres??=[]).RemoveAll(item=>item==null);
        (m.Aliases??=[]).RemoveAll(item=>item==null);
        (m.Cast??=[]).RemoveAll(item=>item==null);
        (m.Chapters??=[]).RemoveAll(item=>item==null);
        (m.Related??=[]).RemoveAll(item=>item==null);
        for(int i=0;i<m.Cast.Count;i++){
            var a=m.Cast[i];
            if(a.Name==null||a.Role==null||a.Actors==null||a.Summary==null||a.Picture==null)
                m.Cast[i]=new(a.Name??"",a.Role??"",a.Actors??"",a.Summary??"",a.Picture??"");
        }
        for(int i=0;i<m.Chapters.Count;i++){
            var c=m.Chapters[i];
            if(c.Name==null||c.Date==null||c.Summary==null)
                m.Chapters[i]=c with {Name=c.Name??"",Date=c.Date??"",Summary=c.Summary??""};
        }
        for(int i=0;i<m.Related.Count;i++){
            var r=m.Related[i];
            if(r.Name==null||r.Type==null)m.Related[i]=r with {Name=r.Name??"",Type=r.Type??""};
        }
        foreach(var ep in season.Episodes)ep.OnlineName??="";
    }

    // A backup can come from a different PC. Re-enable the optional services
    // explicitly here, even when they were enabled by the old profile.
    static partial void ResetRestoredNetwork(Settings settings)
    {
        settings.AutoMetadata = settings.AutoCalendar = settings.AutoDiscovery = false;
        settings.ImportMetadata = false;
        settings.ImportPauseUntil = default;
        settings.BangumiRetryUntil = default;
        settings.NotifyAiring = settings.NotifyFinale = settings.NotifyLocal = false;
        settings.ProxyMode = "系统";
        settings.ProxyEndpoint = "";
    }
}
