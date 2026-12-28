using AnimeDesk;
using System.Text.Json;

internal static class TemporarySeasonChecks
{
    static bool Rejected(Action action)
    {
        try{action();return false;}
        catch(ArgumentException){return true;}
    }

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        var root=Directory.CreateDirectory(Path.Combine(tmp,"temporary-season")).FullName;
        var folder=Directory.CreateDirectory(Path.Combine(root,"videos")).FullName;
        string Video(int n,string title="Cloud"){
            string path=Path.Combine(folder,$"{title} S01E{n:00}.mkv");
            File.WriteAllText(path,"synthetic "+n);
            return path;
        }
        var a=new Season{Series="A",Name="A"};
        var b=new Season{Series="B",Name="B"};
        var state=new LibraryState{Seasons=[a,b],FolderRules=[new(folder,a.Id,0),new(folder,b.Id,4)]};
        string first=Video(1);
        var imported=LibraryImport.Apply(state,await LibraryScanner.ScanAsync(state,[folder]),[folder],null);
        var review=state.Seasons.Single(LibraryScanner.IsFolderReview);
        var file=review.Episodes.Single().Files.Single();
        check(review.FolderReviewSource==new SeasonSource("Cloud",1)&&LibraryScanner.ReviewTitle(review)=="Cloud"&&
            file.Pending&&imported.Added.Count==0,"new review has durable release identity and no metadata invitation");
        int saves=0;
        var edits=new MediaEdits(state,()=>saves++);
        var before=JsonSerializer.Serialize(state);
        string second=Video(2);
        var scan=await LibraryScanner.ScanAsync(state,[second]);
        check(Rejected(()=>LibraryScanner.Destination(state,review.Series,1))&&
            Rejected(()=>edits.Reassign(review,file,[(file,1)],review.Series,1,"正片",true))&&
            Rejected(()=>LibraryScanner.Reassign(state,file,"A",1,1,"正片",true,review))&&
            Rejected(()=>LibraryImport.Apply(state,scan,[second],review,()=>saves++))&&saves==0&&
            before==JsonSerializer.Serialize(state),"preview, manual rebind and explicit imports reject a placeholder before mutation");

        // A broken old rule is a conflict, including when a watched missing cut
        // has the same sampled signature. Never infer an owner from the hash.
        state.FolderRules=[new(folder,review.Id,17)];
        var missing=new MediaFile{Path=Path.Combine(root,"missing.mkv"),Problem="本地视频文件不存在",
            Fingerprint=scan.Entries[second].Fingerprint,Position=43};
        a.Episodes.Add(new(){Number=2,Watched=true,Files=[missing]});
        review.Favorite=true;
        review.Aliases.Add("Other");
        var session=new ImportSession(state,()=>saves++);
        await session.Run([folder],true,null,false);
        check(review.Episodes.Count==2&&review.Episodes.Single(e=>e.Number==2).Files.Single() is
            {Pending:true,Position:0} cut&&cut.Path==second&&missing.Position==43&&missing.Problem!=""&&
            state.FolderRules.Single().Offset==17,"old binding to a review prevents offsets and fingerprint reassignment");
        edits.Unbind(folder);
        var third=Video(3,"Other");
        await session.Run([folder],true,null,false);
        check(review.Episodes.Count==2&&state.Seasons.Single(s=>s.Series=="Other").Episodes.Single().Files.Single()
            is {Pending:false} realFile&&realFile.Path==third,"automatic scans exclude review aliases");

        var archiveEdits=new ArchiveEdits(state,()=>saves++);
        var same=archiveEdits.Edit(null,SeasonDetails.Read(new Season{Series=review.Series,Name=review.Name}));
        archiveEdits.Edit(same,SeasonDetails.Read(same) with {Series="Different"});
        archiveEdits.Edit(same,SeasonDetails.Read(same) with {Series=review.Series});
        check(!LibraryScanner.IsFolderReview(same)&&!LibraryScanner.AmbiguousTarget(state,same.Series,1)&&
            LibraryScanner.Destination(state,same.Series,1)==same,"real title can be created, renamed and selected beside a review");
        edits.Reassign(review,file,[(file,1)],same.Series,1,"正片",true);
        check(!file.Pending&&same.Episodes.Single().Files.Single()==file&&file.Path==first&&
            state.FolderRules.Single().SeasonId==same.Id,"same-name correction binds only the real owner");
        LibraryImport.Apply(state,await LibraryScanner.ScanAsync(state,[second]),[second],same);
        check(review.Episodes.Count==0&&state.Seasons.Contains(review)&&review.Favorite&&review.Aliases.Single()=="Other",
            "explicit reattachment retains even an empty review with user content");
        archiveEdits.Edit(review,SeasonDetails.Read(review) with {Name="Edited review",Series="Edited review"});
        check(review.IsReviewOwner&&review.ImportSource==null&&Rejected(()=>LibraryScanner.Destination(state,review.Series,1)),
            "manual rename of an empty review never makes it a confirmed target");
        var archive=Path.Combine(root,"review.zip");
        using(var db=new Store(Path.Combine(root,"db"))){db.Save(state);db.Backup(archive);}
        using(var db=new Store(Path.Combine(root,"restored"))){
            var restored=db.Restore(archive);
            var retained=restored.Seasons.Single(LibraryScanner.IsFolderReview);
            check(retained.Id==review.Id&&retained.Favorite&&retained.Name=="Edited review"&&
                LibraryScanner.ReviewTitle(retained)=="Cloud"&&!LibraryScanner.IsFolderReview(restored.Seasons.Single(s=>s.Id==same.Id)),
                "backup retains original review title, edits and same-name real owner");
        }
        Legacy(root,first,check);
    }

    static void Legacy(string root,string path,Action<bool,string> check)
    {
        const string name="待确认 · Cloud";
        var legacy=new Season{Series=name,Name=name,Episodes=[new(){Number=1,Files=[new(){Path=path,
            Pending=true,Reason="文件夹识别规则冲突，请确认归属并重新绑定目录"}]}]};
        var real=new Season{Series=name,Name=name,Episodes=[new(){Files=[new(){Pending=true,Reason="其他提示"}]}]};
        using var store=new Store(Path.Combine(root,"old"));
        store.Save(new LibraryState{Seasons=[legacy,real]});
        var state=store.Load();
        var review=state.Seasons.Single(LibraryScanner.IsFolderReview);
        var file=review.Episodes.Single().Files.Single();
        check(review.Id==legacy.Id&&review.FolderReviewSource==new SeasonSource("Cloud",1)&&
            LibraryScanner.Destination(state,name,1)?.Id==real.Id,"old database upgrades only owners with exact conflict evidence");
        var retry=store.Load();
        var orphan=retry.Seasons.Single(LibraryScanner.IsFolderReview);
        LibraryScanner.Reassign(retry,orphan.Episodes.Single().Files.Single(),"Cloud",1,1,"正片",true);
        check(!retry.Seasons.Contains(orphan)&&retry.Seasons.Any(s=>s.Id==real.Id),
            "successful correction removes only the abandoned review shell");
        var before=JsonSerializer.Serialize(state);
        bool failed=false;
        try{new MediaEdits(state,()=>throw new IOException()).Reassign(review,file,[(file,1)],"Cloud",1,"正片",true);}
        catch(IOException){failed=true;}
        check(failed&&file.Pending&&before==JsonSerializer.Serialize(state),"failed correction restores marker, pending version and rules");
        state.Prefs.HeroId=review.Id;
        LibraryScanner.Reassign(state,file,"Cloud",1,1,"正片",true);
        check(state.Seasons.Contains(review)&&review.Episodes.Count==0&&LibraryScanner.IsFolderReview(review),
            "referenced review remains marked after its final version moves");
        state.Prefs.HeroId="";
        LibraryImport.RemoveEmpty(state,review,null);
        check(!state.Seasons.Contains(review)&&state.FolderRules.Single().SeasonId!=review.Id,
            "only an unreferenced empty untouched review can be removed");
    }
}
