using AnimeDesk;

// An older client could remove a season and its capture rows while another
// operation was pending. Model the persisted result, never a real recycle bin.
internal static class GalleryOrphanChecks
{
    static readonly byte[] Png=Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        foreach(bool recycled in new[]{false,true})
            await MissingOwner(Path.Combine(tmp,"old-owner-"+recycled),recycled,check);
        Console.WriteLine("PASS gallery missing registrations: cancellation, stale confirmation, mixed recovery and restart");
    }

    static async Task MissingOwner(string profile,bool recycled,Action<bool,string> check)
    {
        string path=Path.Combine(profile,"shots","removed.png");
        string other=Path.Combine(profile,"shots","keep.png");
        string journal=Path.Combine(profile,".gallery-delete.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path,Png);
        File.WriteAllBytes(other,Png);
        var removed=new Season{Name="Old"};
        var keep=new Season{Name="Old"};
        var a=new Capture{SeasonId=removed.Id,Path="shots/removed.png"};
        var b=new Capture{SeasonId=keep.Id,Path="shots/keep.png",Favorite=true};
        string copy,second;
        using(var db=new Store(profile)){
            var data=new LibraryState{Seasons=[removed,keep],Captures=[a,b]};
            var archive=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            archive.EnsureCaptureIds();
            var operation=GalleryRecovery.Begin(profile,archive.DeleteReceipt,archive.All(),default);
            var targets=operation.Targets().ToArray();
            copy=targets.Single(i=>i.File==path).Safety;
            second=targets.Single(i=>i.File==other).Safety;
            File.Copy(path,copy);
            File.Copy(other,second);
            if(recycled)File.Move(path,path+".mock-bin");
            File.Move(other,other+".mock-bin");
            data.Captures.Remove(a);
            data.Seasons.Remove(removed);
            db.Save(data);
        }
        byte[] plan=File.ReadAllBytes(journal);
        bool Intact()=>File.Exists(path)!=recycled&&File.ReadAllBytes(recycled?path+".mock-bin":path).SequenceEqual(Png)
            &&File.ReadAllBytes(copy).SequenceEqual(Png);
        async Task<GalleryDetachedReview> Review(GalleryFiles files)
        {
            try{await files.RecoverAsync();}
            catch(GalleryDetachedReview review){return review;}
            throw new Exception("No missing-owner review");
        }
        using(var db=new Store(profile)){
            var data=db.Load();
            var archive=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            var files=new GalleryFiles(profile,archive);
            var review=await Review(files);
            check(review.Count==1&&files.RecoveryPending&&Intact()&&File.Exists(second)&&!File.Exists(other),
                "old archive: no implicit approval and no partial recovery");
            // Change the proposed set while the confirmation dialog is open.
            var row=data.Captures.Single();
            data.Captures.Clear();
            try{await files.RecoverAsync(review);check(false,"stale approval must fail");}
            catch(IOException){check(files.RecoveryPending&&Intact()&&File.Exists(second),"recheck missing owners");}
            data.Captures.Add(row);
            var replacement=new Capture{Path=@"shots\REMOVED.png",SeasonId=keep.Id};
            data.Captures.Add(replacement);
            try{await files.RecoverAsync(review);check(false,"replacement must fail");}
            catch(IOException e){check(e is not GalleryDetachedReview&&files.RecoveryPending&&Intact(),"a new owner is not an orphan");}
            data.Captures.Remove(replacement);
            data.Prefs.Offline=true;
            db.Save(data);
            check(File.ReadAllBytes(journal).SequenceEqual(plan),"cancel leaves full plan for next launch");
        }
        using(var db=new Store(profile)){
            var data=db.Load();
            var archive=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            var files=new GalleryFiles(profile,archive);
            var review=await Review(files);
            check(data.Prefs.Offline&&await files.RecoverAsync(review)==GalleryRecoveryResult.DetachedRetained&&
                Intact()&&!files.RecoveryPending&&!File.Exists(second)&&File.ReadAllBytes(other).SequenceEqual(Png),
                "confirmed old conflict preserves orphan and restores verified sibling");
            check(File.ReadAllBytes(Directory.GetFiles(profile,"*.review").Single()).SequenceEqual(plan),
                "full journal retained for manual inspection");
        }
        for(int i=0;i<2;i++){
            using var db=new Store(profile);
            var data=db.Load();
            var archive=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            var files=new GalleryFiles(profile,archive,_=>{},file=>File.Move(file,file+".mock-bin-2"));
            check(await files.RecoverAsync()==GalleryRecoveryResult.None&&Intact()&&data.Seasons.Single().Id==keep.Id&&
                data.Captures.Single() is {Favorite:true} live&&live.Id==b.Id,"no lost or resurrected registration on restart");
            if(i==0)continue;
            await files.DeleteAsync(archive.All());
            check(db.Load().Captures.Count==0&&!files.RecoveryPending&&Intact()&&File.Exists(other+".mock-bin-2")&&
                File.ReadAllBytes(Directory.GetFiles(profile,"*.review").Single()).SequenceEqual(plan),
                "independent deletion does not destroy preserved evidence");
        }
    }
}
