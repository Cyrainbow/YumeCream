using System.Text.Json;
using AnimeDesk;

internal static class LinkPreviewChecks
{
    static readonly string[] Changes=["rules","content","missing","watched","default","slot","name",
        "detached","duplicate","ignored","playback","same-bytes-new-stamp"];

    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        foreach(var id in Changes.Append("relink").Append("overwrite").Append("cross-season")){
            var folder=Directory.CreateDirectory(Path.Combine(tmp,"preview",id)).FullName;
            try{
                if(id=="relink")await Restore(folder,check);
                else if(id=="overwrite")await Replace(folder,check);
                else if(id=="cross-season")await ExplicitSeason(folder,check);
                else await Changed(folder,id,check);
            }catch(Exception e){check(false,$"P-{id} preview/commit expected=complete actual={e.GetType().Name}");}
        }
        Console.WriteLine($"Link previews exercised {Changes.Length} stale/blocked commits and 3 ownership flows.");
    }

    static async Task Changed(string folder,string id,Action<bool,string> check)
    {
        var path=Path.Combine(folder,"Show S02E01.mkv");
        var existing=Path.Combine(folder,"Show S02E01 [720p].mkv");
        File.WriteAllText(path,"version A");
        File.WriteAllText(existing,"resident");
        var resident=new MediaFile{Path=existing};
        var slot=new Episode{Number=1,Name="One"};
        if(id!="slot")slot.Files.Add(resident);
        var target=new Season{Name="Show",Number=2,Episodes=[slot]};
        var state=new LibraryState{Seasons=[target]};
        int saves=0;
        bool idle=true;
        var session=new ImportSession(state,()=>saves++,()=>idle);
        var approved=await session.PreviewLink([path],target);
        switch(id){
            case "rules":state.FolderRules.Add(new(folder,target.Id,0));break;
            case "content":
                var stamp=File.GetLastWriteTimeUtc(path);
                File.WriteAllText(path,"version B");
                File.SetLastWriteTimeUtc(path,stamp);break;
            case "missing":File.Delete(path);break;
            case "watched":slot.Watched=true;break;
            case "default":slot.PreferredFileId=resident.Id;break;
            case "slot":target.Episodes[0]=new(){Number=1,Name="Rebuilt"};break;
            case "name":target.Name="Changed";break;
            case "detached":LibraryScanner.Detach(state,resident);break;
            case "duplicate":slot.Files.AddRange([new(){Path=path},new(){Path=Path.Combine(folder,".",Path.GetFileName(path))}]);break;
            case "ignored":state.IgnoredPaths.Add(path);break;
            case "playback":idle=false;break;
            case "same-bytes-new-stamp":File.SetLastWriteTimeUtc(path,File.GetLastWriteTimeUtc(path).AddMinutes(1));break;
        }
        resident.Position=42;target.Draft="pending edit";
        string before=JsonSerializer.Serialize(state);
        bool rejected=false;
        try{await session.Run([path],false,target,false,approved);}
        catch(InvalidOperationException){rejected=true;}
        var actual=(rejected,saves,session.Busy,JsonSerializer.Serialize(state)==before);
        check(actual==(true,0,false,true),$"P-{id} preview/change/confirm rejected/saves/busy/stable expected=(True, 0, False, True) actual={actual}");
    }

    static async Task Restore(string folder,Action<bool,string> check)
    {
        var path=Path.Combine(folder,"Show S01E01.mkv");
        var sibling=Path.Combine(folder,"Show S01E01 [1080p].mkv");
        File.WriteAllText(path,"first");File.WriteAllText(sibling,"sibling");
        var state=new LibraryState();
        var session=new ImportSession(state,()=>{});
        await session.Run([folder],false,null,false);
        var target=state.Seasons.Single();
        var slot=target.Episodes.Single();
        var cut=slot.Files.Single(f=>f.Path==path);
        cut.Position=84;slot.PreferredFileId=cut.Id;
        LibraryScanner.Detach(state,cut);
        var before=JsonSerializer.Serialize(state);
        var preview=await session.PreviewLink([path],target);
        var details=(preview.Files.Single().Merging,preview.Files.Single().Versions,JsonSerializer.Serialize(state)==before);
        check(details==(true,2,true),$"P-relink detach/preview merge/versions/stable expected=(True, 2, True) actual={details}");
        await session.Run([path],false,target,false,preview);
        var result=(slot.Files.Count,PlaybackSelection.Best(slot)==cut,cut.Position,MediaPathClaims.MarkConflicts(state));
        check(result==(2,true,84d,0),$"P-relink confirm cuts/default/time/conflicts expected=(2, True, 84, 0) actual={result}");
    }

    static async Task Replace(string folder,Action<bool,string> check)
    {
        var path=Path.Combine(folder,"Example S01E01.mkv");
        File.WriteAllText(path,"A");
        var state=new LibraryState();
        var session=new ImportSession(state,()=>{});
        await session.Run([path],false,null,false);
        var old=state.Seasons.Single().Episodes.Single().Files.Single();
        old.Position=84;
        var target=new Season{Name="Other",Number=2};
        state.Seasons.Add(target);
        File.WriteAllText(path,"B");
        var before=JsonSerializer.Serialize(state);
        var preview=await session.PreviewLink([path],target);
        var row=preview.Files.Single();
        var details=(row.Replacement,row.ReplacedOwner.Contains("Example"),JsonSerializer.Serialize(state)==before);
        check(details==(true,true,true),$"P-overwrite preview replacement/origin/stable expected=(True, True, True) actual={details}");
        await session.Run([path],false,target,false,preview);
        var current=target.Episodes.Single().Files.Single();
        var result=(old.Position,old.Path=="",current.Id!=old.Id,current.Position,current.Path==path);
        check(result==(84d,true,true,0d,true),$"P-overwrite commit oldTime/unlinked/newID/newTime/path expected=(84, True, True, 0, True) actual={result}");
    }

    static async Task ExplicitSeason(string folder,Action<bool,string> check)
    {
        var first=Path.Combine(folder,"Show S01E01.mkv");
        var existing=Path.Combine(folder,"Show S02E13.mkv");
        var path=Path.Combine(folder,"Show S02E01.mkv");
        File.WriteAllText(first,"S01");File.WriteAllText(existing,"S02 resident");
        var state=new LibraryState();
        var db=Path.Combine(folder,"store");
        using(var store=new Store(db)){
            void Save()=>store.Save(state);
            var session=new ImportSession(state,Save);
            await session.Run([folder],false,null,false);
            var one=state.Seasons.Single(s=>s.Number==1);
            var two=state.Seasons.Single(s=>s.Number==2);
            var src=one.Episodes.Single().Files.Single();
            var watched=two.Episodes.Single();
            watched.Watched=true;watched.PreferredFileId=watched.Files.Single().Id;
            watched.Files.Single().Position=84;
            new MediaEdits(state,Save).Reassign(one,src,[(src,13)],"Show",1,"正片",true,one);
            File.WriteAllText(path,"S02 new");
            var before=JsonSerializer.Serialize(state);
            var preview=await session.PreviewLink([path],two);
            var row=preview.Files.Single();
            var details=(row.Number,row.IgnoredRule,row.Merging,row.Watched,JsonSerializer.Serialize(state)==before);
            check(details==(1d,true,false,false,true),$"P-cross-season S01+12/S02E01 preview number/ignored/merge/watched/stable expected=(1, True, False, False, True) actual={details}");
            two.Draft="concurrent";watched.Files.Single().Position=85;
            await session.Run([path],false,two,false,preview);
        }
        using var read=new Store(db);
        var saved=read.Load();
        var dest=saved.Seasons.Single(s=>s.Number==2);
        var kept=dest.Episodes.Single(e=>e.Number==13);
        var next=PlaybackSelection.Next(dest)!;
        var result=(next.Number,next.Watched,next.Files.Single().Path==path,kept.Watched,
            kept.PreferredFileId==kept.Files.Single().Id,kept.Files.Single().Position,dest.Draft=="concurrent",
            saved.FolderRules.Single().SeasonId==saved.Seasons.Single(s=>s.Number==1).Id);
        check(result==(1d,false,true,true,true,85d,true,true),
            $"P-cross-season confirm/reopen next/seen/path/keptWatched/default/time/draft/rule expected=(1, False, True, True, True, 85, True, True) actual={result}");
    }
}
