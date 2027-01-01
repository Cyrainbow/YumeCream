using AnimeDesk;

// Stop between the same durable steps as production, without changing the
// system Recycle Bin. Each restart uses a fresh SQLite connection and archive.
internal static class GalleryRecoveryChecks
{
    static readonly byte[] Png=Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    enum Stop { BeforeCopy,AfterCopy,Partial,BeforeCommit,AfterCommit,Cleanup,Offline,Replaced,ChangedSafety,OldJournal }

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        foreach(var stage in Enum.GetValues<Stop>())Interrupt(Path.Combine(tmp,"delete-"+stage),stage,check);
        await NoReceipt(Path.Combine(tmp,"delete-no-receipt"),check);
        await Replacement(Path.Combine(tmp,"delete-replacement"),check);
        Unverified(Path.Combine(tmp,"delete-unverified"),check);
        await PartialWrite(Path.Combine(tmp,"delete-zero"),0,false,check);
        await PartialWrite(Path.Combine(tmp,"delete-header"),8,false,check);
        await PartialWrite(Path.Combine(tmp,"delete-mixed"),8,true,check);
        Console.WriteLine("PASS gallery interrupted deletion: 10 simulated stops, restart, retry and receipt failure");
        if(Environment.GetEnvironmentVariable("YC_GALLERY_RECYCLE_TEST")=="1"){
            string profile=Path.Combine(tmp,"delete-real-recycle");
            using var db=new Store(profile);
            var state=new LibraryState();
            var archive=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
            var files=new GalleryFiles(profile,archive);
            string raw=Path.Combine(profile,"synthetic.png");
            File.WriteAllBytes(raw,Png);
            await files.ImportAsync([raw]);
            var picture=archive.All().Single();
            string managed=GalleryPaths.Resolve(profile,"",picture.Path);
            await files.DeleteAsync([picture]);
            check(File.Exists(raw)&&!File.Exists(managed)&&db.Load().Captures.Count==0&&!GalleryRecovery.Pending(profile),
                "real Windows recycle receipt and SQLite commit");
            Console.WriteLine("PASS actual Windows Recycle Bin: one managed synthetic PNG");
        }
    }

    static void Interrupt(string profile,Stop stage,Action<bool,string> check)
    {
        string external=stage==Stop.Offline?Directory.CreateDirectory(Path.Combine(profile,"external")).FullName:"";
        var first=new Capture{Path="shots/one.png",Favorite=true,StorageRoot=external,AlbumIds=["keep"]};
        var second=new Capture{Path="shots/two.png"};
        string path=GalleryPaths.Resolve(profile,external,first.Path);
        string other=GalleryPaths.Resolve(profile,"",second.Path);
        foreach(string picture in new[]{path,other}){
            Directory.CreateDirectory(Path.GetDirectoryName(picture)!);
            File.WriteAllBytes(picture,Png);
        }
        string safety="";
        string spare=other+".unrelated.recover";
        File.WriteAllBytes(spare,[42]);
        string zip=Path.Combine(profile,"old.zip");
        bool committed=stage is Stop.AfterCommit or Stop.Cleanup;
        void Verify(bool ok,string label)=>check(ok,"gallery recovery "+stage+" "+label);
        using(var database=new Store(profile)){
            var data=new LibraryState{Captures=[first,second]};
            var gallery=new GalleryArchive(data.Captures,()=>database.Save(data),data.Gallery);
            gallery.EnsureCaptureIds();
            if(stage==Stop.OldJournal)database.Backup(zip);
            var items=gallery.All();
            if(stage==Stop.BeforeCopy){
                _=GalleryRecovery.Begin(profile,gallery.DeleteReceipt,items,default);
            }else{
                var copies=new GalleryCopies(profile,"",default);
                string receipt=copies.Preserve(items,gallery.DeleteReceipt);
                safety=Directory.GetFiles(Path.GetDirectoryName(path)!,"one.png.*.recover").Single();
                if(stage!=Stop.AfterCopy){
                    try{
                        copies.Recycle(source=>{
                            File.Move(source,source+".mock-bin");
                            if(stage==Stop.Partial)throw new OperationCanceledException();
                        });
                    }catch(OperationCanceledException)when(stage==Stop.Partial){}
                }
                if(committed)gallery.Remove(items,receipt);
                if(stage==Stop.Cleanup)File.Delete(safety);
                if(stage==Stop.OldJournal)database.Restore(zip);
            }
            // Abrupt exit: neither Complete nor Rollback runs.
        }
        Verify(GalleryRecovery.Pending(profile),"journal published");
        if(stage==Stop.Offline)Directory.Move(external,external+"-disconnected");
        if(stage==Stop.Replaced)File.WriteAllBytes(path,[12]);
        if(stage==Stop.ChangedSafety)File.WriteAllBytes(safety,[13]);
        if(stage is Stop.Offline or Stop.Replaced or Stop.ChangedSafety or Stop.OldJournal){
            using var reopened=new Store(profile);
            var state=reopened.Load();
            var archive=new GalleryArchive(state.Captures,()=>reopened.Save(state),state.Gallery);
            try{GalleryRecovery.Recover(profile,archive);Verify(false,"needs intervention");}
            catch(IOException){Verify(true,"user warned");}
            if(stage==Stop.OldJournal){
                Verify(!GalleryRecovery.Pending(profile)&&File.Exists(safety)&&File.ReadAllBytes(path).SequenceEqual(Png)&&
                    Directory.GetFiles(profile,"*.review").Length==1,"restored database rejects previous deletion");
            }else Verify(GalleryRecovery.Pending(profile),"interruption remains retryable");
            if(stage==Stop.Offline){
                Verify(File.ReadAllBytes(other).SequenceEqual(Png),"available roots recovered independently");
                Directory.Move(external+"-disconnected",external);
            }
            if(stage==Stop.Replaced){
                Verify(File.ReadAllBytes(path).Single()==12&&File.Exists(safety),"replacement protected");
                File.Move(path,path+".user");
            }
            if(stage==Stop.ChangedSafety){
                Verify(!File.Exists(path)&&File.ReadAllBytes(safety).Single()==13,"changed safety never restored");
                File.WriteAllBytes(safety,Png);
            }
        }
        for(int i=0;i<2;i++){
            using var reopened=new Store(profile);
            var state=reopened.Load();
            var archive=new GalleryArchive(state.Captures,()=>reopened.Save(state),state.Gallery);
            bool recovered=GalleryRecovery.Recover(profile,archive);
            Verify(recovered==(i==0&&stage!=Stop.OldJournal)&&!GalleryRecovery.Pending(profile),"idempotent restart");
            if(committed){
                Verify(state.Captures.Count==0&&!File.Exists(path)&&!File.Exists(other),"committed rows never return");
            }else{
                Verify(state.Captures.Count==2&&state.Captures.Single(c=>c.Id==first.Id) is {Favorite:true,AlbumIds:["keep"]}&&
                    state.Captures.Any(c=>c.Id==second.Id)&&File.ReadAllBytes(path).SequenceEqual(Png)&&File.ReadAllBytes(other).SequenceEqual(Png),
                    "originals, IDs and associations restored");
            }
            Verify(File.ReadAllBytes(spare).Single()==42&&(stage==Stop.OldJournal||!File.Exists(safety)),"only owned safety files cleaned");
            state.Prefs.Offline=true;
            reopened.Save(state);
        }
    }

    static async Task NoReceipt(string profile,Action<bool,string> check)
    {
        using var db=new Store(profile);
        var row=new Capture{Path="shots/synthetic.png"};
        var data=new LibraryState{Captures=[row]};
        var archive=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
        var file=GalleryPaths.Resolve(profile,"",row.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file,Png);
        var noReceipt=new GalleryFiles(profile,archive,_=>{},source=>{
            File.Move(source,source+".mock-bin");
            throw new IOException("no recycle receipt");
        });
        try{await noReceipt.DeleteAsync(archive.All());check(false,"missing receipt rejected");}
        catch(IOException){check(!noReceipt.Busy&&!GalleryRecovery.Pending(profile)&&db.Load().Captures.Single().Id==row.Id&&
            File.ReadAllBytes(file).SequenceEqual(Png),"no receipt restores copy, retains record");}
    }

    static async Task PartialWrite(string profile,int bytes,bool mixed,Action<bool,string> check)
    {
        void Verify(bool ok,string label)=>check(ok,$"partial {bytes}B {(mixed?"batch":"single")} {label}");
        var input=Path.Combine(profile,"external.png");
        string original,safety,other,id,second;
        byte[] journal;
        var review=Path.Combine(profile,".gallery-delete.json");
        using(var db=new Store(profile)){
            var data=new LibraryState();
            var gallery=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            var files=new GalleryFiles(profile,gallery);
            File.WriteAllBytes(input,Png);
            await files.ImportAsync([input]);
            await files.ImportAsync([input]);
            gallery.EnsureCaptureIds();
            var items=gallery.All();
            id=items[0].Id;
            second=items[1].Id;
            var plan=GalleryRecovery.Begin(profile,gallery.DeleteReceipt,mixed?items:[items[0]],default);
            journal=File.ReadAllBytes(review);
            var targets=plan.Targets().ToArray();
            (original,safety,_)=targets[0];
            other=GalleryPaths.Resolve(profile,"",items[1].Path);
            File.WriteAllBytes(safety,Png[..bytes]);
            if(mixed)File.Move(other,targets[1].Safety);
            // Simulate exit during copy. No rollback or commit.
        }
        if(mixed){
            using var db=new Store(profile);
            var data=db.Load();
            var gallery=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            // Block renaming the journal but allow reading it and recovering the other picture.
            using var hold=File.OpenRead(review);
            try{await GalleryFiles.RecoverAsync(profile,gallery);Verify(false,"did not defer a locked journal");}
            catch(IOException){
                Verify(GalleryRecovery.Pending(profile)&&File.ReadAllBytes(other).SequenceEqual(Png)&&
                    File.ReadAllBytes(safety).SequenceEqual(Png[..bytes]),"retry after interrupted journal retirement");
            }
        }
        int blocked=0;
        for(int restart=0;restart<2;restart++){
            using var db=new Store(profile);
            var data=db.Load();
            var gallery=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            var files=new GalleryFiles(profile,gallery);
            try{
                var result=await files.RecoverAsync();
                Verify(result==(restart==0?GalleryRecoveryResult.PartialCopyRetained:GalleryRecoveryResult.None),
                    "report retained bytes exactly once");
            }catch(IOException){blocked++;}
            Verify(!files.RecoveryPending&&blocked==0,$"restart {restart+1} no pending deletion");
            var logs=Directory.GetFiles(profile,"*.review");
            Verify(logs.Length==1&&File.ReadAllBytes(logs[0]).SequenceEqual(journal)&&
                File.ReadAllBytes(safety).SequenceEqual(Png[..bytes]),"preserve plan and incomplete copy");
            Verify(File.ReadAllBytes(original).SequenceEqual(Png)&&File.ReadAllBytes(other).SequenceEqual(Png)&&
                data.Captures.Select(c=>c.Id).ToHashSet().SetEquals([id,second]),"intact images and owners");
            data.Prefs.Offline=true;db.Save(data);
        }
        Verify(blocked==0,$"unexpected recovery errors {blocked}/2");
        if(blocked!=0||GalleryRecovery.Pending(profile))return;
        using(var db=new Store(profile)){
            var data=db.Load();
            var gallery=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            var files=new GalleryFiles(profile,gallery,_=>{},path=>File.Move(path,path+".mock-bin"));
            await files.DeleteAsync([gallery.All().Single(i=>i.Id==second)]);
            Verify(db.Load().Captures.Single().Id==id&&File.ReadAllBytes(other+".mock-bin").SequenceEqual(Png),
                "independent deletion commits");
            var root=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(profile)!,Path.GetFileName(profile)+"-target")).FullName;
            await files.MoveAsync(root,true);
            var moved=gallery.All().Single();
            var path=GalleryPaths.Resolve(profile,root,moved.Path);
            File.Move(path,path+".aside");
            await files.RelinkAsync(moved,input);
            Verify(db.Load().Captures.Single() is {} row&&row.Id==id&&row.StorageRoot==root&&row.Path!=moved.Path&&
                File.ReadAllBytes(GalleryPaths.Resolve(profile,root,row.Path)).SequenceEqual(Png)&&
                File.ReadAllBytes(original).SequenceEqual(Png)&&File.ReadAllBytes(safety).SequenceEqual(Png[..bytes])&&
                Directory.GetFiles(profile,"*.review").Length==1&&!files.RecoveryPending,"move and relink after recovery");
        }
    }

    static void Unverified(string profile,Action<bool,string> check)
    {
        using var db=new Store(profile);
        var row=new Capture{Path="shots/test.png"};
        var state=new LibraryState{Captures=[row]};
        var archive=new GalleryArchive(state.Captures,()=>db.Save(state),state.Gallery);
        archive.EnsureCaptureIds();
        var source=GalleryPaths.Resolve(profile,"",row.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllBytes(source,Png);
        var operation=GalleryRecovery.Begin(profile,archive.DeleteReceipt,archive.All(),default);
        var safety=operation.Targets().Single().Safety;
        File.WriteAllBytes(safety,Png[..8]); // Interrupt while the safety copy is still being written.
        void Reject(string label)
        {
            try{GalleryRecovery.Recover(profile,archive);check(false,label);}
            catch(IOException){check(File.ReadAllBytes(source).SequenceEqual(Png)&&File.ReadAllBytes(safety).SequenceEqual(Png[..8]),label);}
        }
        File.Move(source,source+".offline");
        try{GalleryRecovery.Recover(profile,archive);check(false,"missing original with truncated copy");}
        catch(IOException){
            check(GalleryRecovery.Pending(profile)&&!File.Exists(source)&&File.ReadAllBytes(safety).SequenceEqual(Png[..8]),
                "an incomplete copy is never trusted or silently discarded");
        }
        File.Move(source+".offline",source);
        File.WriteAllBytes(safety,[42]);
        try{GalleryRecovery.Recover(profile,archive);check(false,"mismatched prefix");}
        catch(IOException){
            check(GalleryRecovery.Pending(profile)&&File.ReadAllBytes(source).SequenceEqual(Png)&&
                File.ReadAllBytes(safety).Single()==42,"unrelated short file remains protected");
        }
        File.WriteAllBytes(safety,Png[..8]);
        var id=row.Id;
        row.Id=Guid.NewGuid().ToString("N");
        Reject("an unrelated owner at the same path cannot authorize recovery");
        row.Id=id;
        row.StorageRoot=profile;
        Reject("root mismatch cannot retire the plan");
        row.StorageRoot="";
        row.Path="shots/changed.png";
        Reject("relative path mismatch cannot retire the plan");
        row.Path="shots/test.png";
        var file=Path.Combine(profile,".gallery-delete.json");
        File.WriteAllText(file,"{");
        Reject("corrupt journal never authorizes deletion");
        check(!GalleryRecovery.Pending(profile)&&Directory.GetFiles(profile,"*.review").Length==1,
            "corrupt journal kept for inspection without blocking new work");
    }

    static async Task Replacement(string profile,Action<bool,string> check)
    {
        using var db=new Store(profile);
        var data=new LibraryState{Captures=[new(){Path="shots/a.png"},new(){Path="shots/b.png"}]};
        string first=GalleryPaths.Resolve(profile,"",data.Captures[0].Path);
        string other=GalleryPaths.Resolve(profile,"",data.Captures[1].Path);
        Directory.CreateDirectory(Path.GetDirectoryName(first)!);
        File.WriteAllBytes(first,Png);
        File.WriteAllBytes(other,Png);
        var archive=new GalleryArchive(data.Captures,()=>{
            db.Save(data);
            if(data.Captures.Count==0)File.WriteAllBytes(first,[7]); // New file after SQLite commit.
        },data.Gallery);
        int attempts=0;
        var files=new GalleryFiles(profile,archive,_=>{},path=>{
            File.Move(path,path+".mock-bin-"+(++attempts));
            if(attempts==1)File.WriteAllBytes(other,[8]); // Replace the next file during a batch.
        });
        try{await files.DeleteAsync(archive.All());check(false,"changed batch rejected");}
        catch(IOException){
            check(attempts==1&&File.ReadAllBytes(first).SequenceEqual(Png)&&File.ReadAllBytes(other).Single()==8&&
                db.Load().Captures.Count==2&&GalleryRecovery.Pending(profile),"changed second file never recycled");
        }
        File.Move(other,other+".user");
        try{await files.DeleteAsync(archive.All());check(false,"new deletion before recovery");}
        catch(IOException){check(attempts==1&&!File.Exists(other)&&GalleryRecovery.Pending(profile),
            "pending deletion must be resolved separately before another deletion");}
        await files.RecoverAsync();
        check(File.ReadAllBytes(other).SequenceEqual(Png),"safety restored only after replacement moved aside");
        try{await files.DeleteAsync(archive.All());check(false,"cleanup delayed");}
        catch(GalleryCleanupPending){
            check(attempts==3&&db.Load().Captures.Count==0&&File.ReadAllBytes(first).Single()==7&&
                !File.Exists(other)&&GalleryRecovery.Pending(profile),"cleanup failure never rolls back a committed deletion");
        }
        File.Move(first,first+".user");
        await files.RecoverAsync();
        check(!File.Exists(first)&&!File.Exists(other)&&!GalleryRecovery.Pending(profile)&&
            File.ReadAllBytes(first+".user").Single()==7&&File.ReadAllBytes(other+".user").Single()==8,
            "cleanup retry keeps both replacements and never resurrects a committed image");
    }
}
