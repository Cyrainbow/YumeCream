using System.Text.Json.Serialization;

namespace AnimeDesk;

public partial class Season
{
    public int Round {get;set;} = 1;
    // Null identifies records saved before the per-round counter existed.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public double? AutoStartSeconds {get;set;}
}
public partial class WatchSession { public int Round {get;set;} = 1; }
public partial class Settings { public int WatchedPercent {get;set;} = 90; }
public sealed record DetachedVersion(MediaFile File,bool Preferred);
public partial class Episode
{
    // Keep the version with its episode so history and screenshots still refer to the
    // same IDs. Detached versions are never offered for playback or folder discovery.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public List<DetachedVersion>? DetachedVersions {get;set;}
}
public partial class MediaFile
{
    public List<Coverage> Played {get;set;} = [];
    public long Size {get;set;}
    public string Resolution {get;set;} = "";
    public string Problem {get;set;} = "";
    public string Reason {get;set;} = "";
    public bool Pending {get;set;}
    // Old JSON may omit the sample or explicitly store null / whitespace.
    // Treat them alike. Missing evidence must never act as a wildcard.
    [System.Diagnostics.CodeAnalysis.AllowNull]
    public string Fingerprint {get;set=>field=string.IsNullOrWhiteSpace(value)?"":value;} = "";
    public long ModifiedTicks {get;set;}
}

public sealed record Coverage(double Start,double End);

/// <summary>Positions and durations use seconds. Coverage is the union of actual
/// media intervals for ONE cut. Statistics count elapsed wall time instead.</summary>
public static class Watch
{
    internal const double AutoStartThreshold = 60;
    const double TimingTolerance = 0.35;

    public static void Update(LibraryState state, Season season, Episode episode, MediaFile file,
        WatchSession session,double from,double to,double duration,double elapsedSeconds,bool privacy=false)
    {
        if(privacy||state.Prefs.Private||!double.IsFinite(to)||to<0)return;
        if(session.Seconds>0 && session.Round!=season.Round)return;
        if(!double.IsFinite(duration)||duration<=0)duration=file.Duration;
        NormalizeCoverage(file,duration);
        file.Duration=duration;
        if(file.Duration>0)to=Math.Min(file.Duration,to);
        file.Position=to;
        file.UpdatedUtc=DateTime.UtcNow;
        session.Position=to;
        if(!double.IsFinite(from)||from<0||!double.IsFinite(elapsedSeconds)||elapsedSeconds<=0||to<=from)return;
        // Even if a discontinuity slips past the player, a single seek must not
        // turn into a huge interval. Normal playback supports up to 4x.
        if(to-from>elapsedSeconds*4.3+TimingTolerance)return;
        bool regular=episode.Kind=="正片"&&!file.Pending;
        double priorRegularTime=regular?(season.AutoStartSeconds??PriorRegularTime(state,season)):0;
        if(session.Seconds==0){
            session.SeasonId=season.Id;session.EpisodeId=episode.Id;session.FileId=file.Id;
            session.Round=season.Round;
            if(!state.History.Any(h=>h.Id==session.Id))state.History.Add(session);
        }
        session.Seconds+=elapsedSeconds;
        AddCoverage(file.Played,from,to);
        if(file.Pending)return;
        if(regular){
            // Fractional speeds can sum to 59.99999999999995. Snap only the
            // one-minute counter within a nanosecond, never the history row.
            double total=priorRegularTime+elapsedSeconds;
            season.AutoStartSeconds=total>=AutoStartThreshold-1e-9?AutoStartThreshold:total;
        }
        if(!episode.Watched&&file.Duration>0&&file.Played.Sum(x=>x.End-x.Start)>=file.Duration*Math.Clamp(state.Prefs.WatchedPercent,1,100)/100d)
            episode.Watched=true;
        if(season.Manual||!regular)return;
        if(state.Prefs.AutoStart && season.Status=="未标记" && season.AutoStartSeconds>=AutoStartThreshold)season.Status="在看";
        if(state.Prefs.AutoFinish && season.Finished && season.Total>0 && episode.Watched) {
            // Require every regular whole episode from 1 through the confirmed total.
            var seen=season.Episodes.Where(x=>x.Kind=="正片" && x.Number>=1 && x.Number<=season.Total &&
                x.Number==Math.Truncate(x.Number) && x.Watched &&
                (x.Files.Count==0 || x.Files.Any(v=>!v.Pending))).Select(x=>x.Number);
            if(seen.Distinct().Count()==season.Total)season.Status="看完";
        }
    }

    static double PriorRegularTime(LibraryState state,Season season)
    {
        var eligible=season.Episodes.Where(episode=>episode.Kind=="正片"&&!string.IsNullOrWhiteSpace(episode.Id))
            .SelectMany(episode=>episode.Files.Where(file=>!file.Pending&&!string.IsNullOrWhiteSpace(file.Id))
                .Select(file=>(Episode:episode.Id,File:file.Id)))
            .ToHashSet();
        HashSet<string>? legacy=null;
        double elapsed=0;
        foreach(var entry in state.History){
            if(entry.SeasonId!=season.Id||entry.Round!=season.Round||entry.Seconds<=0||
                !double.IsFinite(entry.Seconds))continue;
            if(string.IsNullOrEmpty(entry.EpisodeId)){
                // Pending or detached copies also make an old file-only row ambiguous.
                legacy??=eligible.Select(x=>x.File).Except(DuplicateVersionIds(season)).ToHashSet();
                if(!legacy.Contains(entry.FileId))continue;
            }else if(!eligible.Contains((entry.EpisodeId,entry.FileId)))continue;
            elapsed+=entry.Seconds;
            if(elapsed>=AutoStartThreshold)return AutoStartThreshold;
        }
        return elapsed;
    }

    // Old payloads may explicitly contain null. Position and wall time cannot
    // reconstruct watched intervals, so keep only the union of usable evidence.
    internal static void NormalizeCoverage(MediaFile file,double duration)
    {
        var intervals=file.Played??=[];
        bool ordered=true;
        int count=0;
        for(int i=0;i<intervals.Count;i++){
            var r=intervals[i];
            if(r==null||!double.IsFinite(r.Start)||!double.IsFinite(r.End)||r.Start<0||r.End<=r.Start||
                duration>0&&(r.Start>=duration||r.End>duration+TimingTolerance))continue;
            if(count>0&&r.Start<=intervals[count-1].End)ordered=false;
            if(count!=i)intervals[count]=r;
            count++;
        }
        if(count<intervals.Count)intervals.RemoveRange(count,intervals.Count-count);
        if(ordered)return;
        intervals.Sort((a,b)=>a.Start.CompareTo(b.Start));
        count=0;
        for(int i=0;i<intervals.Count;i++){
            var next=intervals[i];
            if(count==0||next.Start>intervals[count-1].End)intervals[count++]=next;
            else if(next.End>intervals[count-1].End)intervals[count-1]=new(intervals[count-1].Start,next.End);
        }
        intervals.RemoveRange(count,intervals.Count-count);
    }

    static void AddCoverage(List<Coverage> intervals,double from,double to)
    {
        var i=intervals.FindIndex(r=>r.End>=from);
        if(i<0){intervals.Add(new(from,to));return;}
        var j=i;
        while(j<intervals.Count && intervals[j].Start<=to){
            from=Math.Min(from,intervals[j].Start);
            to=Math.Max(to,intervals[j].End);
            j++;
        }
        intervals.RemoveRange(i,j-i);
        intervals.Insert(i,new(from,to));
    }
    internal static IEnumerable<MediaFile> AllVersions(Episode episode) =>
        episode.DetachedVersions is { } list ? episode.Files.Concat(list.Select(v=>v.File)) : episode.Files;

    internal static HashSet<string> DuplicateVersionIds(Season season)=>season.Episodes.SelectMany(AllVersions)
        .GroupBy(f=>f.Id).Where(g=>g.Skip(1).Any()).Select(g=>g.Key).ToHashSet();

    public static void MarkUnwatched(Episode episode)
    {
        episode.Watched=false;
        foreach(var file in AllVersions(episode))file.Played.Clear();
    }

    public static void Rewatch(Season season)
    {
        season.Round++;
        season.AutoStartSeconds=0;
        season.Status="在看";
        season.Manual=false;
        foreach(var ep in season.Episodes){
            ep.Watched=false;
            foreach(var f in AllVersions(ep)){
                f.Position=0;
                f.EndedNaturally=false;
                f.UpdatedUtc=default;
                f.Played.Clear();
            }
        }
    }
}
