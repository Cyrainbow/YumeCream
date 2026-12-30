using YumeCream.Mini;

namespace AnimeDesk;

// Converts the child's samples into the same progress contract used by the main player.
// The child cannot select an arbitrary library file, write history or grant sound.
internal sealed class MiniTimeline(IReadOnlyList<PlayerItem> items,PlaybackPoint initial,bool privacy)
{
    internal PlaybackPoint Point {get;private set;}=initial;
    bool awaitingLoad;
    long last,flushed;
    readonly PlaybackClock clock=new();

    internal MiniClip CreateClip(string[] sidecars,string language)
    {
        Point=Point with{Sidecars=sidecars};
        var item=items[Point.Index];
        return new(Point.Index,item.Path,Point.Position,Point.Playing,Point.Rate,Point.Software,
            Point.AutoNext&&item.CanAutoNext,Point.Index+1<items.Count,sidecars,Point.Preferred,
            Point.SubHidden,Point.Delay,language);
    }

    // A true result asks the coordinator to open the next file. Any progress returned
    // in the same call still belongs to the previous episode.
    internal bool Receive(MiniEvent msg,long now,bool hidden,out PlayerProgress? progress)
    {
        progress=null;
        var point=Point;
        if(msg.Index!=point.Index||msg.Kind=="settings")return false;
        if(msg.Kind=="loaded")awaitingLoad=false;
        if(awaitingLoad)return false;
        if(double.IsFinite(msg.Duration)&&double.IsFinite(msg.Position)&&msg.Duration>0&&msg.Position>=0){
            var to=msg.Ended?msg.Duration:Math.Min(msg.Position,msg.Duration);
            var interval=last>0&&point.Playing&&msg.Kind is not ("loaded" or "seek")?(now-last)/1000d:0;
            var diff=to-point.Position;
            var elapsed=clock.Measure(interval,diff,point.Rate);
            if(!msg.Playing||msg.Ended)clock.Reset();
            bool flush=msg.Kind is not ("progress" or "loaded" or "seek")||now-flushed>4700||!msg.Playing;
            if(!privacy&&(diff!=0||msg.Kind is "ended" or "next" or "return" or "detail" or "hidden" or "exit")){
                progress=new(items[point.Index],to,msg.Duration,
                    elapsed,elapsed>0?point.Position:to,to,
                    flush,msg.Ended,point.SessionId);
            }
            last=now;
            if(flush)flushed=now;
            // A hidden sample can arrive before subtitle discovery has finished.
            // Keep the last selection only within this clip and its allowed sidecars.
            var selected=msg.SubHidden&&msg.Preferred==""?point.Preferred:msg.Preferred;
            if(selected.Length>0&&!selected.StartsWith('@')&&!point.Sidecars.Contains(selected,StringComparer.OrdinalIgnoreCase))
                selected="";
            Point=point with{Position=to,Playing=msg.Playing,Rate=double.IsFinite(msg.Speed)?Math.Clamp(msg.Speed,.25,4):point.Rate,
                Preferred=selected,SubHidden=msg.SubHidden};
        }
        int index=point.Index+1;
        if(msg.Kind!="next"||index>=items.Count)return false;
        var item=items[index];
        Point=Point with{Index=index,Position=item.ResumeSeconds,Preferred="",Sidecars=[],Playing=!hidden,
            FileId=item.Id,SessionId=Guid.NewGuid().ToString("N")};
        clock.Reset();
        last=flushed=0;
        awaitingLoad=true;
        return true;
    }
}
