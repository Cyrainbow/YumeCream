using AnimeDesk;
using System.Text.Json;

internal static class GalleryCatalogChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var old=JsonSerializer.Deserialize<LibraryState>("""{"Captures":[{"Path":"a.png"},{"Id":"","Path":"b.png","AlbumIds":null}]}""")!;
        old.Captures.Add(new(){Id=old.Captures[0].Id,Path="c.png"});
        CaptureIdentity.FoldDuplicates(old.Captures);
        check(old.Captures.All(c=>c.Id!=""&&c.AlbumIds.Count==0)&&old.Captures.Select(c=>c.Id).Distinct().Count()==3&&
            old.Gallery is {Blur:false,BySeries:false,StorageRoot:""},"legacy rows get independent IDs and safe defaults");
        old.Gallery.Albums=[null!,new("duplicate","A"),new("duplicate","B"),new("","Unnamed"),new("ok","Useful")];
        var repaired=new GalleryArchive(old.Captures,()=>{},old.Gallery);
        check(repaired.Albums is [{Name:"Useful"}],"invalid or ambiguous albums are not selectable");
        try{repaired.DeleteAlbum("duplicate");check(false,"ambiguous album was deleted");}
        catch(InvalidOperationException){}
        repaired.RenameAlbum("ok","Renamed");
        check(old.Gallery.Albums.Count==5&&repaired.Albums.Single().Name=="Renamed","unrelated albums remain editable without discarding data");
        var file=new MediaFile{Path="original.mkv",Position=84};
        var episode=new Episode{Files=[file],Number=5,Watched=true};
        var season=new Season{Name="Season II",Series="Series",Number=2,Episodes=[episode],Aliases=["別名"]};
        var data=new LibraryState{Seasons=[season]};
        var root=Path.GetFullPath("test-profile");
        var storage=Path.GetFullPath("test-captures");
        var queue=PlaybackQueue.Create(season,episode,file,_=>"Episode",out _)!;
        int saves=0;
        bool fail=false;
        void Save(){if(fail)throw new IOException();saves++;}
        var gallery=new GalleryArchive(data.Captures,Save,data.Gallery);
        var registry=new CaptureRegistry(data,queue,root,gallery,storage);
        string Shot(string name)=>Path.Combine(storage,"YumeCream","shots",name+".png");
        var first=new PlayerCapture(queue.Items[0],12.5,Shot("original"),false){GroupId=Guid.NewGuid().ToString("N")};
        var second=first with{Path=Shot("captioned"),Subtitles=true};
        void Reject(Action action,string label)
        {
            bool rejected=false;
            try{action();}catch(Exception e)when(e is InvalidOperationException or ArgumentException or IOException or InvalidDataException){rejected=true;}
            check(rejected,label);
        }
        void Rollback(Action action,string label)
        {
            string before=JsonSerializer.Serialize(data);
            var records=data.Captures.ToArray();
            fail=true;
            try{action();throw new Exception("missed failure "+label);}
            catch(IOException){}
            finally{fail=false;}
            check(JsonSerializer.Serialize(data)==before&&records.SequenceEqual(data.Captures),"local rollback "+label);
        }
        Reject(()=>registry.Register(first with{Path=Path.Combine(root,"outside.png")}),"reject capture outside configured root");
        Reject(()=>registry.Register(first with{Path=(storage[0]=='X'?"Y":"X")+@":\shots\other.png"}),"reject other drive");
        Reject(()=>registry.Register(first with{Path="shots/relative.png"}),"reject working-directory relative capture");
        registry.Register(second);
        check(registry.ToggleFavorite(second),"first registered half can be starred");
        Rollback(()=>registry.Register(first),"delayed registration");
        registry.Register(first);
        registry.Register(second);
        var pair=gallery.Groups(data.Seasons).Single();
        check(pair.CanReplay&&CaptureRegistry.ResolveReplay(data.Seasons,gallery,pair.Primary)?.File==file,"usable cut can replay");
        file.Pending=true;
        check(!gallery.Groups(data.Seasons).Single().CanReplay&&CaptureRegistry.ResolveReplay(data.Seasons,gallery,pair.Primary)==null,
            "pending cut disables replay even after rendering");
        file.Pending=false;
        check(pair.Id==first.GroupId&&pair.Items.Count==2&&!pair.Primary.Subtitles&&pair.Items.All(i=>i.Favorite&&
            i.StorageRoot==storage&&!Path.IsPathRooted(i.Path))&&saves==3,"retry adopts existing pair star, clean first");
        check(gallery.LatestFavoriteItem(season.Id) is {Subtitles:false} artwork&&artwork.StorageRoot==storage,
            "featured image carries storage root and selects clean variant");
        check(!registry.ToggleFavorite(second)&&gallery.All().All(i=>!i.Favorite),"player unstars the entire pair");
        pair=gallery.Groups(data.Seasons).Single();
        Rollback(()=>gallery.SetFavorite([pair.Primary],true),"batch favorite");
        gallery.SetFavorite([pair.Primary],true);
        var album=gallery.CreateAlbum(" A ");
        var other=gallery.CreateAlbum("B");
        Reject(()=>gallery.CreateAlbum("a"),"duplicate album refused");
        Reject(()=>gallery.RenameAlbum(other," "),"empty album refused");
        Rollback(()=>gallery.RenameAlbum(other,"Renamed"),"rename");
        gallery.RenameAlbum(other,"Renamed");
        Rollback(()=>gallery.SetAlbum([pair.Primary],album,true),"album membership");
        gallery.SetAlbum([pair.Primary],album,true);
        gallery.SetAlbum([pair.Primary],other,true);
        int before=saves;
        gallery.SetAlbum(pair.Items,other,true);
        check(saves==before&&gallery.All().All(i=>i.AlbumIds.SequenceEqual([album,other]))&&pair.Primary.AlbumIds.Count==0,
            "one image in many albums, idempotent, snapshots detached");
        var search=new GalleryFilter("別名",2,5,pair.CreatedUtc.ToLocalTime().Date,true,true,"PNG",album,season.Id);
        check(gallery.Groups(data.Seasons,search).Single() is {Primary.Subtitles:true,Items.Count:2,SourceFile:"original.mkv"},
            "combined local-date, caption, album, alias and source filters retain both images");
        foreach(var wrong in new[]{search with{Season=1},search with{Episode=4},search with{Date=DateTime.MinValue},
            search with{Format="jpeg"},search with{AlbumId="unknown"},search with{Favorite=false},search with{Text="unknown"}})
            check(gallery.Groups(data.Seasons,wrong).Count==0,"each filter restricts the intersection");
        Rollback(()=>gallery.DeleteAlbum(album),"delete album");
        gallery.DeleteAlbum(album);
        check(gallery.All().All(i=>i.AlbumIds.SequenceEqual([other]))&&gallery.Albums.Single().Name=="Renamed",
            "album deletion leaves all originals and other memberships");
        gallery.SetAlbum([pair.Primary],other,false);
        check(gallery.All().All(i=>i.AlbumIds.Count==0),"remove from album targets group");
        Rollback(()=>gallery.CreateAlbum("With pictures",[pair.Primary]),"new album and selected pictures");
        before=saves;
        string together=gallery.CreateAlbum("With pictures",[pair.Primary]);
        check(saves==before+1&&gallery.All().All(i=>i.AlbumIds.SequenceEqual([together])),"one commit creates album with entire group");
        Rollback(()=>gallery.SetDisplay(true,true,210),"display");
        gallery.SetDisplay(true,true,210);
        var restored=JsonSerializer.Deserialize<LibraryState>(JsonSerializer.Serialize(data))!;
        var again=new GalleryArchive(restored.Captures,Save,restored.Gallery);
        check(again.Blur&&again.BySeries&&again.TileHeight==210&&again.Groups(restored.Seasons).Single().Id==pair.Id&&
            again.All().Select(i=>i.Id).SequenceEqual(gallery.All().Select(i=>i.Id)),"display settings and stable pair survive JSON");
        var imported=new Capture{Imported=true,Path="shots/import.jpg"};
        Rollback(()=>gallery.AddImports([imported]),"imports");
        gallery.AddImports([imported]);
        GalleryItem Imported()=>gallery.All().Single(i=>i.Imported);
        Rollback(()=>gallery.Link(Imported(),season.Id,episode.Id,""),"link");
        gallery.Link(Imported(),season.Id,episode.Id,"");
        check(gallery.Groups(data.Seasons,new(Episode:5,Format:"jpg")).Single().Primary.Id==imported.Id&&
            CaptureRegistry.ResolveReplay(data.Seasons,gallery,Imported())==null,"manually linked episode does not invent a replay cut");
        Reject(()=>gallery.Link(pair.Primary,"","",""),"cannot overwrite a captured origin");
        var item=Imported();
        void Move()=>gallery.Relocate([(item,storage,"shots/moved.jpg")],storage);
        Rollback(Move,"relocation");
        Move();
        Reject(()=>gallery.RequireCurrent([pair.Primary,item]),"preflight detects stale file before disk work");
        check(!gallery.IsCurrent(item)&&gallery.StorageRoot==storage&&Imported().Id==item.Id,"move invalidates stale snapshots only");
        Reject(()=>gallery.Remove([pair.Primary,item]),"stale item cancels whole batch");
        Rollback(()=>gallery.Remove([pair.Primary,Imported()]),"remove");
        gallery.Remove([pair.Primary]);
        check(gallery.All().Count==2&&gallery.Groups(data.Seasons,new(Subtitles:true)).Single().Primary.Favorite,
            "remove one version leaves the other intact");
        check(episode.Watched&&file.Position==84&&data.History.Count==0,"catalog never edits playback");
        Replay(check);
        Proof(check);
        FilteredVersions(check);
    }

    static void FilteredVersions(Action<bool,string> check)
    {
        var token=Guid.NewGuid().ToString("N");
        var day=new DateTime(2025,5,5,12,0,0,DateTimeKind.Local);
        Capture Shot(string path,bool sub)=>new(){Path=path,GroupId=token,SeasonId="s",EpisodeId="e",FileId="f",
            CreatedUtc=day.AddDays(sub?1:0).ToUniversalTime(),Subtitles=sub};
        var clean=Shot("shots/clean.png",false);
        var sub=Shot("shots/sub.jpg",true);
        var gallery=new GalleryArchive([sub,clean],()=>{});
        void Expect(GalleryFilter filter,params Capture[] expected)
        {
            var groups=gallery.Groups([],filter);
            check(groups.SelectMany(g=>g.MatchingItems).Select(i=>i.Id).SequenceEqual(expected.Select(c=>c.Id)),
                $"filtered export {filter} expected {expected.Length}, received {groups.Sum(g=>g.MatchingItems.Count)}");
            if(expected.Length!=0)
                check(groups.Single() is {Items.Count:2} pair&&pair.Primary.Id==expected[0].Id,
                    "matching version first, both versions remain available in preview");
        }
        Expect(new(Subtitles:false),clean);
        Expect(new(Subtitles:true),sub);
        Expect(new(),clean,sub);
        Expect(new(Date:day,Format:".PNG"),clean);
        Expect(new(Date:day.AddDays(1),Format:"JPG"),sub);
        Expect(new(Date:day,Format:"jpg"));
        Expect(new(Format:"png",Subtitles:true));
        sub.Path="shots/sub.png";sub.CreatedUtc=clean.CreatedUtc;
        Expect(new(Date:day,Format:"png"),clean,sub);
        var selection=gallery.Groups([],new(Subtitles:true)).Single().Primary;
        gallery.SetFavorite([selection],true);
        string album=gallery.CreateAlbum("Pair",[selection]);
        Expect(new(AlbumId:album,Favorite:true),clean,sub);
        check(gallery.All().All(i=>i.Favorite&&i.AlbumIds.Contains(album)),"filtered selection still edits the whole group");
    }

    static void Replay(Action<bool,string> check)
    {
        var scratch=Directory.CreateTempSubdirectory("GalleryReplay-");
        try{
            string path=Path.Combine(scratch.FullName,"cut.mkv");
            File.WriteAllBytes(path,[1,2,3,4]);
            var cut=new MediaFile{Path=path,Position=84};
            var episode=new Episode{Number=7,Files=[cut],PreferredFileId=cut.Id,Watched=true};
            var season=new Season{Name="Series",Number=2,Episodes=[episode]};
            var imported=new Capture{Path="shots/import.png",Imported=true,Position=19};
            var state=new LibraryState{Seasons=[season],Captures=[imported],
                History=[new(){SeasonId=season.Id,EpisodeId=episode.Id,FileId=cut.Id,Seconds=31}]};
            string WatchSnapshot()=>JsonSerializer.Serialize(new{state.Seasons,state.History});
            string watch=WatchSnapshot();
            int saves=0;
            var archive=new GalleryArchive(state.Captures,()=>saves++);
            GalleryGroup Group()=>archive.Groups(state.Seasons).Single(g=>g.Id==imported.Id);
            void Blocked(string reason){
                var current=Group();
                check(!current.CanReplay&&CaptureRegistry.ResolveReplay(state.Seasons,archive,current.Primary)==null,
                    "both projection and replay refuse "+reason);
            }
            archive.Link(Group().Primary,season.Id,"","");
            check(Group() is {SeasonNumber:2,EpisodeNumber:null},"season link displays only season");
            Blocked("season without episode");
            archive.Link(Group().Primary,season.Id,episode.Id,"");
            check(Group() is {EpisodeNumber:7,SourceFile:""},"episode link does not infer the preferred file");
            Blocked("episode without cut");
            archive.Link(Group().Primary,season.Id,episode.Id,cut.Id);
            var source=Group();
            check(source.CanReplay&&source.VideoPath==path&&File.Exists(source.VideoPath)&&
                source.Primary is {Imported:true,ReplayLabel:"从头播放",StartPosition:0,Position:19}&&
                CaptureRegistry.ResolveReplay(state.Seasons,archive,source.Primary)?.File==cut,
                "linked import starts at zero regardless of legacy position and saved progress");
            var queue=PlaybackQueue.Create(season,episode,cut,_=>"Episode",out _)!;
            var registry=new CaptureRegistry(state,queue,scratch.FullName,archive);
            registry.Register(new(queue.Items[0],0,Path.Combine(scratch.FullName,"shots","zero.png"),false));
            var zero=archive.Groups(state.Seasons).Single(g=>!g.Primary.Imported);
            check(zero.CanReplay&&zero.Primary is {ReplayLabel:"回到这一刻",StartPosition:0,Position:0}&&
                CaptureRegistry.ResolveReplay(state.Seasons,archive,zero.Primary)?.File==cut,
                "real zero-second capture is still a timed replay");
            cut.Problem="文件失联";
            Blocked("missing file marker");
            cut.Problem="";
            cut.Pending=true;
            Blocked("unconfirmed cut");
            cut.Pending=false;
            cut.Path="";
            Blocked("lost path");
            cut.Path=path;
            var duplicate=new MediaFile{Id=cut.Id,Path=Path.Combine(scratch.FullName,"other.mkv")};
            episode.Files.Add(duplicate);
            Blocked("duplicate file identity");
            episode.Files.Reverse();
            duplicate.Pending=true;
            Blocked("duplicate even with only one playable cut");
            episode.Files.Remove(duplicate);
            season.Episodes.Add(new(){Id=episode.Id});
            Blocked("duplicate episode identity");
            season.Episodes.RemoveAt(1);
            state.Seasons.Add(new(){Id=season.Id});
            Blocked("duplicate season identity");
            state.Seasons.RemoveAt(1);
            var version=new MediaFile{Path=path,Position=17};
            episode.Files=[version];
            Blocked("new version occupying the same path");
            check(CaptureRegistry.ResolveReplay(state.Seasons,archive,zero.Primary)==null,
                "previously rendered timed replay cannot follow a replacement");
            episode.Files=[cut];
            check(Group().CanReplay&&CaptureRegistry.ResolveReplay(state.Seasons,archive,source.Primary)?.File==cut&&
                CaptureRegistry.ResolveReplay(state.Seasons,archive,zero.Primary)?.File==cut,
                "restoring exact cut re-enables both entry points");
            check(saves==4&&version.Position==17&&watch==WatchSnapshot(),
                "only three links and the capture commit, no changes to progress, history or preferred version");
        }finally{scratch.Delete(true);}
    }

    static void Proof(Action<bool,string> check)
    {
        var root=Guid.NewGuid().ToString("N");
        Capture Shot(string path,bool sub)=>new(){Path=path,GroupId=root,SeasonId="s",EpisodeId="e",FileId="f",Subtitles=sub};
        foreach(var mutate in new Action<Capture>[] {c=>c.GroupId="",c=>c.FileId="other",c=>c.SeasonId="other",c=>c.EpisodeId="",
            c=>c.Position=.001,c=>c.Imported=true,c=>c.Subtitles=false}){
            var a=Shot("a.png",false);
            var b=Shot("b.png",true);
            mutate(b);
            var gallery=new GalleryArchive([a,b],()=>{});
            gallery.ToggleFavorite(GalleryItem.Of(a));
            check(gallery.Groups([]).Count==2&&a.Favorite&&!b.Favorite,"ambiguous frame evidence stays independent");
        }
        var first=Shot("one.png",false);
        var second=Shot("ONE.png",false);
        var differentRoot=Shot("one.png",false);
        first.AlbumIds=["album1"];
        second.AlbumIds=["album2"];
        differentRoot.StorageRoot="other";
        List<Capture> rows=[first,second,differentRoot];
        CaptureIdentity.FoldDuplicates(rows);
        check(rows.SequenceEqual([first,differentRoot])&&first.AlbumIds.SequenceEqual(["album1","album2"]),
            "duplicate repair preserves memberships without merging storage roots");
    }
}
