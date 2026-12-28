using AnimeDesk;

static class HistoryReplayChecks
{
    sealed class Sample
    {
        internal readonly MediaFile File=new(){Path="original.mkv",Fingerprint="original",Position=84,Size=100};
        internal readonly MediaFile Other=new(){Path="other.mkv",Fingerprint="other",Position=17};
        internal readonly Episode Episode;
        internal readonly Season Season;
        internal readonly WatchSession Session;
        internal readonly LibraryState State;

        internal Sample()
        {
            Episode=new(){Number=1,Files=[File,Other],PreferredFileId=Other.Id};
            Season=new(){Name="原季度",Number=1,Round=2,Status="看完",Manual=true,Episodes=[Episode]};
            Session=new(){SeasonId=Season.Id,EpisodeId=Episode.Id,FileId=File.Id,Position=21,Seconds=7,Round=1};
            State=new(){Seasons=[Season],History=[Session]};
        }

        internal HistoryQuery.Row Read()=>HistoryQuery.Read(State,"",40,0).Rows.First(r=>r.Session==Session);

        internal bool Unchanged()=>File.Position==84&&Other.Position==17&&Session.Position==21&&Session.Seconds==7&&
            Season is {Status:"看完",Manual:true};
    }

    internal static void Run(Action<bool,string> check)
    {
        foreach(var issue in new[]{"both playable","missing","pending"})
        foreach(var reverse in new[]{false,true}){
            var x=new Sample();
            x.Other.Id=x.File.Id;
            x.Other.Pending=issue=="pending";
            if(issue=="missing")x.Other.Problem="失联";
            if(reverse)x.Episode.Files.Reverse();
            var row=x.Read();
            check(row.CurrentFile(x.State)==null&&x.Unchanged()&&x.State.History.Count==1,
                $"history rejects duplicate versions ({issue}, reverse={reverse})");
            x.Episode.Files.Remove(x.Other);
            check(row.CurrentFile(x.State)==null&&x.Read().CurrentFile(x.State)==x.File,
                "ambiguous row requires a fresh view even after correction");
        }

        void Invalid(string name,Action<Sample> change)
        {
            var x=new Sample();
            change(x);
            check(x.Read().CurrentFile(x.State)==null&&x.Unchanged(),"history rejects "+name);
        }
        Invalid("blank session",x=>x.Session.Id=" ");
        Invalid("duplicate session",x=>x.State.History.Add(new(){Id=x.Session.Id,SeasonId=x.Season.Id}));
        Invalid("empty season",x=>x.Session.SeasonId=x.Season.Id="");
        Invalid("null season",x=>x.Session.SeasonId=x.Season.Id=null!);
        Invalid("duplicate season",x=>x.State.Seasons.Add(new(){Id=x.Season.Id}));
        Invalid("duplicate episode",x=>x.Season.Episodes.Add(new(){Id=x.Episode.Id}));
        Invalid("blank episode",x=>x.Session.EpisodeId=x.Episode.Id=" ");
        Invalid("empty file",x=>x.Session.FileId=x.File.Id="");
        Invalid("blank path",x=>x.File.Path=" ");
        Invalid("no content evidence",x=>x.File.Fingerprint="");
        Invalid("only pending source",x=>x.File.Pending=true);
        Invalid("missing source with preferred alternative",x=>x.File.Problem="失联");
        Invalid("duplicate ID on another episode",x=>x.Season.Episodes.Add(new(){Files=[new(){Id=x.File.Id}]}));
        Invalid("duplicate ID of a detached version",x=>x.Episode.DetachedVersions=[new(new(){Id=x.File.Id},false)]);

        void Stale(string name,Action<Sample> change)
        {
            var x=new Sample();
            var row=x.Read();
            change(x);
            check(row.CurrentFile(x.State)==null&&x.Unchanged(),"stale history rejects "+name);
        }
        Stale("cleared history",x=>new ArchiveEdits(x.State,()=>{}).ClearHistory());
        Stale("replacement session",x=>x.State.History[0]=new(){Id=x.Session.Id,SeasonId=x.Season.Id,
            EpisodeId=x.Episode.Id,FileId=x.File.Id});
        Stale("season removal",x=>x.State.Seasons.Clear());
        Stale("episode removal",x=>x.Season.Episodes.Clear());
        Stale("replacement at same path",x=>x.Episode.Files[0]=new(){Id=x.File.Id,Path=x.File.Path,Fingerprint="new"});
        Stale("different owner with identical evidence",x=>x.Episode.Files[0]=new(){
            Id=x.File.Id,Path=x.File.Path,Fingerprint=x.File.Fingerprint,Size=x.File.Size});
        Stale("file changed in place",x=>x.File.Fingerprint="new");
        Stale("different size",x=>x.File.Size++);
        Stale("different path",x=>x.File.Path="moved.mkv");
        Stale("session redirected to existing cut",x=>x.Session.FileId=x.Other.Id);
        Stale("same ID becomes ambiguous",x=>x.State.Seasons.Add(new(){Id=x.Season.Id}));
        Stale("episode identity becomes ambiguous",x=>x.Season.Episodes.Insert(0,new(){Id=x.Episode.Id}));
        Stale("reassigned episode",x=>{
            x.Season.Episodes.Clear();
            var destination=new Season{Episodes=[x.Episode]};
            x.State.Seasons.Add(destination);
            x.Session.SeasonId=destination.Id;
        });

        var valid=new Sample();
        valid.Episode.PreferredFileId=valid.File.Id;
        var current=valid.Read();
        valid.Episode.Files.Reverse();
        valid.Episode.PreferredFileId=valid.Other.Id;
        var source=current.CurrentFile(valid.State);
        check(source==valid.File&&current.ResumePosition==16&&valid.Unchanged(),"history follows exact prior-round source despite default change");
        var queue=PlaybackQueue.Create(valid.Season,valid.Episode,source,EpisodeQuery.Label,out _);
        check(queue?.Start.File==valid.File&&valid.Unchanged()&&valid.State.History.Count==1,"history queue retains the selected cut without writing");
        valid.Session.Position=2;
        check(valid.Read().ResumePosition==0,"short history rewind clamps to zero");
        valid.File.Pending=true;
        check(PlaybackQueue.Create(valid.Season,valid.Episode,valid.File,EpisodeQuery.Label,out _)?.Start.File==valid.File,
            "a deliberately selected pending version remains available for manual playback");
    }
}
