using AnimeDesk;

static class GalleryChecks
{
    static void CheckExport(Action<bool,string> check)
    {
        var dir=Directory.CreateTempSubdirectory("GalleryExport-");
        try{
            var source=Path.Combine(dir.FullName,"shot.png");
            var target=Path.Combine(dir.FullName,"copy.png");
            File.WriteAllText(source,"frame");
            File.WriteAllText(target,"previous");
            check(!CaptureExport.Copy(source,Path.Combine(dir.FullName,".","shot.png")),"same target no-op");
            try{CaptureExport.Copy(source,target,overwrite:false);check(false,"collision should not replace user image");}
            catch(IOException){}
            check(File.ReadAllText(target)=="previous"&&dir.GetFiles().Length==2,"batch export refuses existing files and cleans staging");
            var copy=Path.Combine(dir.FullName,"new.png");
            check(CaptureExport.Copy(source,copy,overwrite:false)&&File.ReadAllText(copy)=="frame","batch export creates new files");
            File.Delete(copy);
            using(var locked=File.OpenRead(target)){
                try{CaptureExport.Copy(source,target);check(false,"locked destination preserved");}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            }
            check(File.ReadAllText(target)=="previous"&&dir.GetFiles().Length==2,"failed export cleans its staging file");
            check(CaptureExport.Copy(source,target)&&File.ReadAllText(target)=="frame"&&File.ReadAllText(source)=="frame",
                "export commits only the complete copy");
        }finally{dir.Delete(true);}
    }

    public static void Run(Action<bool,string> check)
    {
        CheckExport(check);
        foreach(bool missingEpisode in new[]{false,true}){
            var file=new MediaFile{Path="legacy.mkv"};
            var ep=new Episode{Files=[file]};
            if(missingEpisode)ep.Id="";else file.Id="";
            var owner=new Season{Episodes=[ep]};
            var data=new LibraryState{Seasons=[owner]};
            var queue=PlaybackQueue.Create(owner,ep,file,_=>"legacy",out _)!;
            var root=Path.GetTempPath();
            var registry=new CaptureRegistry(data,queue,root,new GalleryArchive(data.Captures,()=>{}));
            var frame=new PlayerCapture(queue.Items[0],7,Path.Combine(root,"shots","same.png"),false);
            registry.Register(frame);
            registry.Register(frame);
            check(data.Captures.Count==1&&registry.ToggleFavorite(frame)&&data.Captures.Single().Favorite,
                "incomplete episode/file identity keeps one retried capture and can star it");
            var shot=data.Captures.First();
            data.Captures.Add(new Capture{SeasonId=shot.SeasonId,EpisodeId=shot.EpisodeId,FileId=shot.FileId,
                Path=shot.Path,Position=shot.Position,Subtitles=shot.Subtitles});
            try{registry.Register(frame);check(false,"ambiguous legacy retry refused");}
            catch(InvalidOperationException){}
            check(data.Captures.Count==2&&shot.Favorite,"ambiguous old rows remain separate");
        }
        var first=new MediaFile{Path="a.mkv",Position=84};
        var preferred=new MediaFile{Path="a2.mkv",Position=19};
        var episode=new Episode{Files=[preferred,first],PreferredFileId=preferred.Id};
        var season=new Season{Episodes=[episode],Manual=true,Status="看完"};
        var other=new Season();
        List<Season> seasons=[other,season];
        var start=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        Capture Shot(int index,bool favorite=false)=>new(){
            SeasonId=season.Id,EpisodeId=episode.Id,FileId=first.Id,Path=$"shots/{index}.png",
            Favorite=favorite,Position=12.5+index,CreatedUtc=start.AddMinutes(index)};
        var a=Shot(1,true);
        var b=Shot(2,true);
        var c=Shot(3);
        var d=Shot(4,true);d.SeasonId=other.Id;
        List<Capture> rows=[a,c,b,d];
        bool fail=false;
        int writes=0;
        void Save(){if(fail)throw new IOException();writes++;}
        var gallery=new GalleryArchive(rows,Save);
        var items=gallery.ForSeason(season.Id).ToArray();
        check(gallery.HasCaptures(season.Id)&&!gallery.HasCaptures("missing")&&
            gallery.LatestFavorite(season.Id)==b.Path&&gallery.LatestFavorite("missing")==null,
            "gallery projection scopes available and latest favorite to one season");
        check(items.Select(i=>i.Path).SequenceEqual([b.Path,a.Path,c.Path])&&writes==0,
            "gallery sorts favorites first, then newest, without writing");

        var item=items[0];
        var target=CaptureRegistry.ResolveReplay(seasons,gallery,item);
        check(target is {} exact&&exact.Season==season&&exact.Episode==episode&&exact.File==first&&item.Position==14.5,
            "gallery replay uses captured cut and time instead of current default");
        first.Problem="missing";
        check(CaptureRegistry.ResolveReplay(seasons,gallery,item)==null&&gallery.IsCurrent(item),
            "lost media keeps screenshot available but disables replay");
        first.Problem="";first.Path="new/location.mkv";
        check(CaptureRegistry.ResolveReplay(seasons,gallery,item)?.File==first,
            "verified file move keeps screenshot linked by stable ID");
        episode.Files.Remove(first);
        check(CaptureRegistry.ResolveReplay(seasons,gallery,item)==null,
            "detached screenshot never plays the remaining cut");
        episode.Files.Add(first);
        var duplicate=new MediaFile{Id=first.Id,Path="duplicate.mkv"};
        episode.Files.Add(duplicate);
        check(CaptureRegistry.ResolveReplay(seasons,gallery,item)==null,"ambiguous screenshot cannot pick a cut");
        episode.Files.Remove(duplicate);

        b.SeasonId=other.Id;
        try{gallery.ToggleFavorite(item);throw new Exception("accepted stale menu");}catch(InvalidOperationException){}
        check(CaptureRegistry.ResolveReplay(seasons,gallery,item)==null&&b.Favorite&&writes==0&&
            gallery.LatestFavorite(season.Id)==a.Path,"reassignment retires old menu and refreshes queries");
        b.SeasonId=season.Id;
        rows.Remove(b);
        check(CaptureRegistry.ResolveReplay(seasons,gallery,item)==null&&!gallery.IsCurrent(item),
            "removed screenshot cannot replay from stale menu");
        rows.Insert(2,b);
        fail=true;
        try{gallery.ToggleFavorite(item);throw new Exception("missing save failure");}catch(IOException){}
        check(b.Favorite&&writes==0,"gallery favorite rollback");
        fail=false;
        check(!gallery.ToggleFavorite(item)&&writes==1&&gallery.LatestFavorite(season.Id)==a.Path,
            "gallery favorite retry refreshes featured selection");
        try{gallery.ToggleFavorite(item);throw new Exception("accepted stale star");}catch(InvalidOperationException){}
        check(!b.Favorite&&writes==1,"repeated old menu cannot invert a newer favorite");

        var repeated=Shot(2,true);repeated.Path="SHOTS\\2.PNG";
        rows.Insert(3,repeated);
        var before=rows.ToArray();
        fail=true;
        try{gallery.Register(Shot(2));throw new Exception("missing merge failure");}catch(IOException){}
        check(rows.SequenceEqual(before)&&!b.Favorite&&repeated.Favorite&&writes==1,
            "duplicate merge rollback keeps original objects, order and flags");
        fail=false;
        gallery.Register(Shot(2));
        gallery.Register(Shot(2));
        check(rows.SequenceEqual([a,c,b,d])&&b.Favorite&&writes==2,
            "duplicate merge retry preserves a favorite once");

        var old=Shot(5);old.EpisodeId="";
        var similar=Shot(5);similar.EpisodeId="";similar.CreatedUtc=old.CreatedUtc.AddDays(-1);
        rows.AddRange([old,similar]);
        var legacy=gallery.ForSeason(season.Id).Single(i=>i.CreatedUtc==old.CreatedUtc);
        check(gallery.ToggleFavorite(legacy)&&old.Favorite&&!similar.Favorite&&rows.Count==6&&
            CaptureRegistry.ResolveReplay(seasons,gallery,legacy)==null,
            "missing legacy episode ID keeps separate rows and cannot authorize replay");
        check(season.Manual&&season.Status=="看完"&&first.Position==84&&preferred.Position==19&&
            episode.PreferredFileId==preferred.Id,"gallery actions leave progress and preferences intact");
    }
}
