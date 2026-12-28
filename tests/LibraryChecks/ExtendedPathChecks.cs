using AnimeDesk;
using System.Text.Json;

internal static class ExtendedPathChecks
{
    static string Long(string path)=>@"\\?\"+path;
    static IEnumerable<MediaFile> Active(LibraryState state)=>
        state.Seasons.SelectMany(s=>s.Episodes).SelectMany(e=>e.Files);
    static bool Refused(Action action)
    {
        try{action();return false;}
        catch(InvalidOperationException){return true;}
        catch(ArgumentException){return true;}
    }

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        Keys(check);
        var root=Directory.CreateDirectory(Path.Combine(tmp,"extended-keys")).FullName;
        await LiteralPaths(root,check);
        foreach(bool reverse in new[]{false,true}){
            string order=reverse?"extended-first":"ordinary-first";
            string dir=Directory.CreateDirectory(Path.Combine(root,order)).FullName;
            foreach(bool sameBatch in new[]{false,true})
                await Import(dir,order,reverse,sameBatch,check);
            await RestoreAndCorrect(dir,order,reverse,check);
            await Overwrite(dir,order,reverse,check);
            await Migrate(dir,order,reverse,check);
        }
        Console.WriteLine("Extended paths exercised four import orders, two backups, two overwrites, literal names, root migration and lexical UNC/device checks.");
    }

    // No network or device accesses. Comparison must not turn a literal
    // extended component into an ordinary path with different Win32 semantics.
    static void Keys(Action<bool,string> check)
    {
        var comparer=FolderBindings.Comparer;
        void Equivalent(string tag,string left,string right)
        {
            check(FolderBindings.CanUse(left)&&FolderBindings.CanUse(right)&&LibraryScanner.SameFolder(left,right)&&
                comparer.Equals(left,right)&&comparer.Equals(right,left)&&comparer.GetHashCode(left)==comparer.GetHashCode(right)&&
                new HashSet<string>(comparer){left,right}.Count==1,tag+" comparison key and hash");
        }
        Equivalent("drive root",@"D:\",@"\\?\d:\");
        Equivalent("drive folder",@"D:/番剧/./s01/../S02/",@"\\?\d:\番剧\S02");
        Equivalent("UNC root",@"\\server\share",@"\\?\UNC\SERVER\SHARE\");
        Equivalent("UNC leaf",@"\\server\share\a\..\b\Part.mkv",@"\\?\unc\SERVER\share\B\part.mkv");
        check(!comparer.Equals(@"\\?\UNC\server\one\a",@"\\server\two\a")&&
            !comparer.Equals(@"\\?\D:\a",@"E:\a"),"different shares and drives stay distinct");
        foreach(string tail in new[]{"."," "}){
            string literal=Long(@"D:\folder"+tail+@"\clip.mkv");
            check(FolderBindings.CanUse(literal)&&FolderBindings.Key(literal)==literal&&
                !comparer.Equals(literal,@"D:\folder\clip.mkv")&&!FolderBindings.CanUse(@"D:\folder"+tail+@"\clip.mkv"),
                "literal extended suffix does not alias a trimmed folder");
        }
        string[] unsafePaths=[@"\\.\D:\clip.mkv",@"\\.\pipe\video",@"\\?\GLOBALROOT\Device\Volume1\clip.mkv",
            @"\\?\Volume{01234567-0123-4567-abcd-0123456789ab}\clip.mkv",@"\??\D:\clip.mkv",
            @"\\?\D:clip.mkv",@"\\?\D:\part\..\clip.mkv",@"\\?\D:\.\clip.mkv",@"\\?\D:\dir/clip.mkv",
            @"\\?\D:\\clip.mkv",@"\\?\UNC\server",@"\\?\UNC\server\..\clip.mkv",@"D:\clip.mkv.",
            @"D:\clip.mkv ",@"D:\clip.mkv:stream",@"\\?\D:\NUL.txt",@"D:\aux .mkv",@"D:\LPT¹.mkv",
            @"D:\conout$", @"D:relative.mkv",@"\\server\pipe\clip.mkv",@"\\?\UNC\server\IPC$\clip.mkv",""];
        for(int i=0;i<unsafePaths.Length;i++)
            check(!FolderBindings.CanUse(unsafePaths[i])&&!comparer.Equals(unsafePaths[i],@"D:\clip.mkv"),
                $"unsupported Win32 form {i} stays isolated");
        check(FolderBindings.UnsafeUnder(@"\\?\UNC\server\share\root\dir.\a",@"\\SERVER\share\root")&&
            FolderBindings.UnsafeUnder(@"D:\media\raw \a",@"\\?\D:\media")&&
            !FolderBindings.UnsafeUnder(@"\\?\D:\media.\a",@"D:\media")&&
            !FolderBindings.UnsafeUnder(@"\\?\D:\media2\dir.\a",@"D:\media")&&
            !FolderBindings.UnsafeUnder(@"\\?\D:\media\dir\a",@"D:\media"),"literal path risk is limited to the affected root");
    }

    static async Task LiteralPaths(string root,Action<bool,string> check)
    {
        string deep=Long(Path.Combine(root,new string('m',110),new string('n',110),new string('o',60)));
        Directory.CreateDirectory(deep);
        string clip=Path.Combine(deep,"Deep S01E01.mkv");
        File.WriteAllText(clip,"deep fixture");
        var deepLibrary=new LibraryState();
        await new ImportSession(deepLibrary,()=>{}).Run([clip],false,null,false);
        var deepCut=Active(deepLibrary).Single();
        check(deepCut.Path==clip&&File.ReadAllText(deepCut.Path)=="deep fixture"&&await LibraryScanner.CanResumeAsync(deepCut),
            "long IO keeps the extended prefix and remains readable");
        foreach(string suffix in new[]{"."," "}){
            var dir=Long(Path.Combine(root,"literal"+suffix));
            string path=Path.Combine(dir,"Example S01E01.mkv");
            Directory.CreateDirectory(dir);
            try{
                File.WriteAllText(path,"literal bytes");
                var state=new LibraryState();
                await new ImportSession(state,()=>{}).Run([path],false,null,false);
                var file=Active(state).Single();
                check(file.Path==path&&File.ReadAllText(file.Path)=="literal bytes","literal location remains openable with its prefix");
                var before=JsonSerializer.Serialize(state);
                check(Refused(()=>LibraryScanner.PreviewRoot(state,root,root+"-next"))&&
                    Refused(()=>LibraryScanner.MoveRoot(state,root+"-next",Long(root)))&&before==JsonSerializer.Serialize(state),
                    "literal descendants block partial moves in either direction");
            }finally{
                // Remove only the test fixture, using the exact extended name.
                File.Delete(path);
                Directory.Delete(dir);
            }
        }
    }

    static async Task Import(string parent,string order,bool reverse,bool sameBatch,Action<bool,string> check)
    {
        string label=order+(sameBatch?" together":" sequential");
        string dir=Directory.CreateDirectory(Path.Combine(parent,sameBatch?"together":"separate")).FullName;
        string path=Path.Combine(dir,"Example S01E01.mkv");
        string copy=Path.Combine(dir,"Example S01E02.mkv");
        File.WriteAllText(path,"identical contents");
        string first=reverse?Long(path):path;
        string next=reverse?path:Long(path);
        var state=new LibraryState();
        var imports=new ImportSession(state,()=>{});
        string[] selection=sameBatch?[first,next]:[first];
        await imports.Run(selection,false,null,false);
        check(Active(state).Count()==1,label+" first scan counts one physical file");
        var file=Active(state).First();
        var season=state.Seasons.Single();
        var ep=season.Episodes.Single();
        file.Position=17;
        ep.Watched=true;
        ep.PreferredFileId=file.Id;
        state.History.Add(new(){SeasonId=season.Id,EpisodeId=ep.Id,FileId=file.Id,Seconds=17});
        await imports.Run([next],false,null,false);
        var preview=await imports.PreviewLink([next,first],season);
        await imports.Run([first,next],false,season,false,preview);
        check(preview.Files.Count==1&&preview.Files[0].Versions==1&&Active(state).Count()==1&&
            ep.Files.Single()==file&&file.Position==17&&ep.Watched&&ep.PreferredFileId==file.Id&&
            state.History.Single().FileId==file.Id&&File.ReadAllText(file.Path)=="identical contents",
            label+" repeated import and explicit preview keep the live owner and usable path");
        File.Copy(path,copy);
        await imports.Run([dir,Long(dir)],false,null,false);
        check(state.Roots.Count==1&&Active(state).Count()==2&&Active(state).Any(f=>f.Id!=file.Id&&
            f.Fingerprint==file.Fingerprint&&f.Position==0&&LibraryScanner.SameFolder(f.Path,copy)),
            label+" identical bytes at a different path remain independent");
    }

    static async Task RestoreAndCorrect(string parent,string order,bool reverse,Action<bool,string> check)
    {
        var dir=Directory.CreateDirectory(Path.Combine(parent,"legacy")).FullName;
        var path=Path.Combine(dir,"Example S01E03.mkv");
        File.WriteAllText(path,"preserved media");
        var state=new LibraryState{Roots=[dir]};
        LibraryScanner.Apply(state,await LibraryScanner.ScanAsync(state,[path]));
        var original=Active(state).Single();
        original.Position=31;
        var duplicate=new MediaFile{Path=reverse?path:Long(path),Fingerprint=original.Fingerprint,Position=75};
        if(reverse)original.Path=Long(path);
        var wrong=new Season{Name="Other",Series="Other",Episodes=[new(){Number=8,Watched=true,Files=[duplicate]}]};
        state.Seasons.Add(wrong);
        if(reverse)state.Seasons.Reverse();
        state.History.Add(new(){SeasonId=wrong.Id,EpisodeId=wrong.Episodes[0].Id,FileId=duplicate.Id,Seconds=75});
        string zip=Path.Combine(parent,"legacy.zip");
        using(var source=new Store(Path.Combine(parent,"previous"))){source.Save(state);source.Backup(zip);}
        string db=Path.Combine(parent,"restored");
        using(var store=new Store(db)){
            state=store.Restore(zip);
            var cut=Active(state).Single(f=>f.Id==duplicate.Id);
            check(Active(state).All(f=>f.Problem==MediaPathClaims.Problem)&&MediaPathClaims.Duplicate(state,path)&&
                MediaPathClaims.Duplicate(state,Long(path)),order+" restored duplicate aliases blocked before playback");
            var scan=await LibraryScanner.ScanAsync(state,[Long(path)]);
            check(Refused(()=>LibraryScanner.Apply(state,scan)),order+" explicit rescan cannot select a legacy winner");
            var edits=new MediaEdits(state,()=>store.Save(state));
            edits.Detach(cut);
            await new ImportSession(state,()=>store.Save(state)).Run([Long(dir)],false,null,false);
            var keep=Active(state).Single();
            check(keep.Id==original.Id&&keep.Position==31&&keep.Problem=="",order+" explicit correction keeps the selected identity");
            edits.Detach(keep);
            await new ImportSession(state,()=>store.Save(state)).Run([dir],false,null,false);
            check(!Active(state).Any()&&state.IgnoredPaths.Count==1,order+" opposite spelling respects an ordinary unlink");
            state.IgnoredPaths=[path,Long(path)];
            var before=JsonSerializer.Serialize(state);
            var retryScan=await LibraryScanner.ScanAsync(state,[path]);
            try{LibraryImport.Apply(state,retryScan,[path],null,()=>throw new IOException());}
            catch(IOException){}
            check(before==JsonSerializer.Serialize(state),order+" failed import restores all legacy ignored aliases");
            await new ImportSession(state,()=>store.Save(state)).Run([reverse?path:Long(path)],false,null,false);
        }
        using var read=new Store(db);
        state=read.Load();
        var archived=state.Seasons.Single(s=>s.Id==wrong.Id).Episodes.Single().DetachedVersions!.Single().File;
        check(Active(state).Single() is {Problem:"",Position:31} restored&&restored.Id==original.Id&&
            archived.ExcludedDuplicate&&archived.Id==duplicate.Id&&archived.Position==75&&
            state.History.Single().FileId==archived.Id&&state.IgnoredPaths.Count==0&&File.ReadAllText(restored.Path)=="preserved media",
            order+" manual reimport and restart retain archived ownership without resurrecting it");
    }

    static async Task Overwrite(string parent,string order,bool reverse,Action<bool,string> check)
    {
        string dir=Directory.CreateDirectory(Path.Combine(parent,"overwrite")).FullName;
        string path=Path.Combine(dir,"Example S01E01.mkv");
        string first=reverse?Long(path):path;
        string next=reverse?path:Long(path);
        File.WriteAllText(path,"cut A");
        var state=new LibraryState();
        var session=new ImportSession(state,()=>{});
        await session.Run([first],false,null,false);
        var original=Active(state).Single();
        original.Position=49;
        File.WriteAllText(next,"cut B");
        await session.Run([next],false,null,false);
        check(Active(state).Single() is {Position:0} current&&current.Id!=original.Id&&original.Overwritten is {} proof&&
            FolderBindings.Comparer.Equals(proof.Path,first),order+" alias overwrite keeps progress on old version");
        File.WriteAllText(first,"cut A");
        await session.Run([first],false,null,false);
        check(Active(state).Single()==original&&original.Position==49,order+" original bytes restore across alternate spellings");
    }

    static async Task Migrate(string parent,string order,bool reverse,Action<bool,string> check)
    {
        string dir=Directory.CreateDirectory(Path.Combine(parent,"source")).FullName;
        string to=Directory.CreateDirectory(Path.Combine(parent,"destination")).FullName;
        string path=Path.Combine(dir,"Example S01E04.mkv");
        File.WriteAllText(path,"move test");
        string oldRoot=reverse?dir:Long(dir);
        string dest=reverse?Long(to):to;
        var owner=new Season{Name="Destination",Series="Destination"};
        var state=new LibraryState{Seasons=[owner],FolderRules=[new(oldRoot,owner.Id,3)]};
        await new ImportSession(state,()=>{}).Run([reverse?Long(dir):dir],false,null,false);
        check(owner.Episodes.SingleOrDefault()?.Number==7,order+" applies opposite-spelling directory offset once");
        var file=Active(state).Single();
        var collision=Path.Combine(reverse?to:Long(to),Path.GetFileName(path));
        var edits=new MediaEdits(state,()=>{});
        state.IgnoredPaths.Add(collision);
        var before=JsonSerializer.Serialize(state);
        check(Refused(()=>edits.MoveRoot(oldRoot,dest))&&before==JsonSerializer.Serialize(state),
            order+" migration detects an alias of a protected destination");
        state.IgnoredPaths.Clear();
        state.FolderRules.Add(new(reverse?to:Long(to),owner.Id,-4));
        check(Refused(()=>LibraryScanner.PreviewRoot(state,oldRoot,dest)),order+" conflicting projected rules rejected");
        state.FolderRules[^1]=state.FolderRules[^1] with{Offset=3};
        check(Refused(()=>LibraryScanner.PreviewRoot(state,dir,Long(dir))),order+" cannot migrate onto same path");
        edits.MoveRoot(oldRoot,dest);
        check(LibraryScanner.SameFolder(file.Path,collision)&&LibraryScanner.SameFolder(state.Roots.Single(),dest)&&
            LibraryScanner.SameFolder(state.FolderRules.Single().Folder,dest)&&File.ReadAllText(path)=="move test",
            order+" projected aliases merge one directory rule and preserve physical media");
    }
}
