using YumeCream.Mini;

namespace AnimeDesk;

// All methods are entered from the host dispatcher. Scan continuations must
// belong to this session and this episode before they can publish a clip.
internal sealed class MiniHandoff(IReadOnlyList<PlayerItem> items,PlaybackPoint start,bool privacy,
    Action<PlayerProgress> report,Func<PlayerItem,CancellationToken,Task<IDisposable>>? acquire=null) : IDisposable
{
    readonly MiniTimeline timeline=new(items,start,privacy);
    readonly CancellationTokenSource lifetime=new();
    int generation;
    IDisposable? mediaLease;
    internal PlaybackPoint Point=>timeline.Point;
    internal bool SaveFailed {get;private set;}

    internal async Task<MiniClip?> PrepareAsync(string language,Func<string,CancellationToken,IEnumerable<string>> lookup)
    {
        if(lifetime.IsCancellationRequested)return null;
        int opening=++generation;
        var point=Point;
        var token=lifetime.Token;
        // A manually added track can follow twelve auto-discovered sidecars.
        // Prioritize it only among paths supplied by the originating player.
        var sidecars=point.Sidecars.OrderByDescending(path=>string.Equals(path,point.Preferred,StringComparison.OrdinalIgnoreCase));
        string[] files;
        try{
            files=await Task.Run(()=>sidecars.Concat(lookup(items[point.Index].Path,token))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray(),token);
        }catch(OperationCanceledException){return null;}
        catch(Exception){files=sidecars.Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToArray();}
        bool Stale()=>token.IsCancellationRequested||opening!=generation||Point.Index!=point.Index;
        if(Stale())return null;
        if(acquire!=null){
            IDisposable next;
            try{next=await acquire(items[point.Index],token);}
            catch(Exception)when(Stale()){return null;}
            if(Stale()){next.Dispose();return null;}
            mediaLease?.Dispose();
            mediaLease=next;
        }
        return timeline.CreateClip(files,language);
    }

    internal bool Receive(MiniEvent message,long now,bool hidden)
    {
        if(lifetime.IsCancellationRequested||acquire!=null&&mediaLease==null)return false;
        var advance=timeline.Receive(message,now,hidden,out var sample);
        if(sample!=null){
            try{report(sample);}
            catch(Exception){SaveFailed=true;}
        }
        if(advance){mediaLease?.Dispose();mediaLease=null;}
        return advance;
    }

    // The child can never grant permission to play audio or replace host shortcuts.
    internal MiniSettings? Presentation(MiniSettings current,MiniSettings? value)=>
        privacy||value==null||lifetime.IsCancellationRequested?null:current with{
            Left=value.Left,Top=value.Top,Width=value.Width,Opacity=value.Opacity,
            SubtitleScale=value.SubtitleScale,Snap=value.Snap,Edge=value.Edge,PauseEdge=value.PauseEdge
        };

    public void Dispose()
    {
        if(lifetime.IsCancellationRequested)return;
        lifetime.Cancel();
        lifetime.Dispose();
        mediaLease?.Dispose();mediaLease=null;
    }
}

// A spontaneous double-click and an acknowledgement for an earlier hide
// cannot satisfy the deadline for the latest host request.
internal sealed class MiniHideGuard
{
    long sequence;
    bool awaitingHide;
    internal long Pending {get;private set;}
    internal long Begin()
    {
        awaitingHide=true;
        return Pending=++sequence;
    }
    // Show cancels the watchdog, but cannot prove a retiring child actually
    // processed hide. A return that overtook it must respect the pause policy.
    internal string ReturnMode(MiniSettings options)=>
        awaitingHide&&!options.ResumeOnShow?"pause":options.ReturnMode;
    internal void Cancel()=>Pending=0;
    internal bool Acknowledge(long request)
    {
        if(request!=0&&request==sequence)awaitingHide=false;
        if(request==0||request!=Pending)return false;
        Pending=0;
        return true;
    }
}
