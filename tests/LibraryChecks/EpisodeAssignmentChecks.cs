using AnimeDesk;
using System.Text.Json;

internal static class EpisodeAssignmentChecks
{
    internal static void Run(string tmp,Action<bool,string> check)
    {
        foreach(int shift in new[]{1,-1})
        foreach(bool reverse in new[]{false,true})
        foreach(bool reverseLibrary in new[]{false,true}){
            var root=Path.Combine(tmp,$"shift-{shift}-{reverse}-{reverseLibrary}");
            int start=shift==1?1:2;
            var low=new MediaFile{Path=Path.Combine(root,$"Test - {start:D2} [720p].mkv")};
            var high=new MediaFile{Path=Path.Combine(root,$"Test - {start:D2} [1080p].mkv")};
            var last=new MediaFile{Path=Path.Combine(root,$"Test - {start+1:D2}.mkv"),Position=98,Duration=100};
            var e1=new Episode{Number=start,Files=[low,high]};
            var e2=new Episode{Number=start+1,Watched=true,Files=[last]};
            var s=new Season{Series="Test",Name="Test",Episodes=reverseLibrary?[e2,e1]:[e1,e2]};
            var state=new LibraryState{Seasons=[s],
                History=[new(){SeasonId=s.Id,EpisodeId=e2.Id,FileId=last.Id,Seconds=20,Position=98}],
                Captures=[new(){SeasonId=s.Id,EpisodeId=e2.Id,FileId=last.Id,Path="shots/test.png",Favorite=true}]};
            using(var db=new Store(root)){
                var edits=new MediaEdits(state,()=>db.Save(state));
                edits.SetDefault(e1,high);
                var plan=new[]{low,high,last}.Select(f=>(f,MediaNames.Parse(f.Path).Number+shift)).ToArray();
                edits.Reassign(s,low,reverse?plan.Reverse():plan,s.Series,1,"正片",false);
            }
            using var reopened=new Store(root);
            state=reopened.Load();
            var season=state.Seasons.Single();
            var first=season.Episodes.Single(e=>e.Number==start+shift);
            var second=season.Episodes.Single(e=>e.Number==start+shift+1);
            check(season.Episodes.Count==2&&!first.Watched&&second.Watched&&PlaybackSelection.Next(season)==first,
                "shift preserves manual watched and next "+root);
            check(first.Files.Count==2&&first.PreferredFileId==high.Id&&PlaybackSelection.Best(first)?.Id==high.Id,
                "shift keeps explicit default after reopening");
            check(second.Files.Single().Id==last.Id&&second.Files[0].Position==98&&state.History.Single().EpisodeId==second.Id&&
                state.Captures.Single().EpisodeId==second.Id&&state.Captures[0].Favorite,"shift keeps history, capture and position together");
        }
        Transfers(check);
        Collision(check);
        ExplicitLink(tmp,check);
        Console.WriteLine("PASS 8 overlapping shifts, partial and cross-season moves, defaults, collisions, pending and explicit imports");
    }

    static void Transfers(Action<bool,string> check)
    {
        foreach(bool movePreferred in new[]{true,false})
        foreach(bool targetPreferred in new[]{true,false}){
            var a=new MediaFile();
            var b=new MediaFile{Position=59};
            var remaining=new Episode{Number=1,Watched=true,Files=[a,b],PreferredFileId=movePreferred?b.Id:a.Id};
            var c=new MediaFile();
            var target=new Episode{Number=2,Files=[c],PreferredFileId=targetPreferred?c.Id:""};
            var from=new Season{Series="From",Episodes=[remaining],AutoStartSeconds=59};
            var to=new Season{Series="To",Episodes=[target],AutoStartSeconds=0,Manual=true,Status="看完"};
            var h=new WatchSession{SeasonId=from.Id,EpisodeId=remaining.Id,FileId=b.Id,Seconds=59};
            var state=new LibraryState{Seasons=[from,to],History=[h],
                Captures=[new(){SeasonId=from.Id,EpisodeId=remaining.Id,FileId=a.Id},new(){SeasonId=from.Id,EpisodeId=remaining.Id,FileId=b.Id}]};
            new MediaEdits(state,()=>{}).Reassign(from,b,[(b,2)],to.Series,1,"正片",false);
            check(remaining.Watched&&!target.Watched&&remaining.Files.Single()==a&&target.Files.SequenceEqual([c,b]),
                "partial move keeps watched on source and preserves unrelated versions");
            check(remaining.PreferredFileId==(movePreferred?"":a.Id)&&target.PreferredFileId==(targetPreferred?c.Id:movePreferred?b.Id:""),
                "existing target preference wins and untouched preference survives");
            check(h.EpisodeId==target.Id&&h.SeasonId==to.Id&&state.Captures[0].SeasonId==from.Id&&
                state.Captures[1].SeasonId==to.Id&&b.Position==59,"only moved version changes owner");
            check(from.AutoStartSeconds==0&&to.AutoStartSeconds==59&&to.Manual&&to.Status=="看完","cross-season seconds count once");
        }
        var left=new MediaFile();
        var right=new MediaFile();
        var one=new Episode{Number=1,Files=[left],PreferredFileId=left.Id,Watched=true};
        var two=new Episode{Number=2,Files=[right],PreferredFileId=right.Id};
        var season=new Season{Series="Series",Episodes=[one,two]};
        var library=new LibraryState{Seasons=[season]};
        var edits=new MediaEdits(library,()=>{});
        edits.Reassign(season,left,[(left,2),(right,1)],season.Series,1,"正片",false);
        check(!one.Watched&&two.Watched&&two.PreferredFileId==left.Id&&one.PreferredFileId==right.Id,
            "swapped episodes carry both preferences and exactly one watched marker");
        two.DetachedVersions=[new(new(),false)];
        edits.Reassign(season,left,[(left,3)],season.Series,1,"正片",false);
        check(two.Watched&&two.Files.Count==0&&two.DetachedVersions.Count==1&&!season.Episodes.Single(e=>e.Number==3).Watched,
            "detached versions retain original watched episode");
    }

    static void Collision(Action<bool,string> check)
    {
        var a=new MediaFile();
        var b=new MediaFile();
        var e1=new Episode{Number=1,Files=[a],PreferredFileId=a.Id};
        var e2=new Episode{Number=2,Files=[b],PreferredFileId=b.Id,Watched=true};
        var pending=new MediaFile{Pending=true,Reason="unknown"};
        var held=new Episode{Number=3,Files=[pending]};
        var s=new Season{Series="S",Episodes=[e1,e2,held]};
        var state=new LibraryState{Seasons=[s]};
        int commits=0;
        var edits=new MediaEdits(state,()=>commits++);
        void Refuse(string name,Action act){
            string before=JsonSerializer.Serialize(state);
            try{act();throw new Exception("expected rejection "+name);}catch(InvalidOperationException){}
            check(commits==0&&JsonSerializer.Serialize(state)==before,name);
        }
        Refuse("competing defaults do not depend on request order",()=>edits.Reassign(s,a,[(a,4),(b,4)],"S",1,"正片",false));
        var spare=new MediaFile();
        e2.Files.Add(spare);
        Refuse("ambiguous watched split remains untouched",()=>edits.Reassign(s,b,[(b,4),(spare,5)],"S",1,"正片",false));
        e2.Files.Remove(spare);
        var bad=new Episode{Id=e1.Id,Number=4};
        s.Episodes.Add(bad);
        Refuse("ambiguous episode IDs blocked",()=>edits.Reassign(s,a,[(a,4)],"S",1,"正片",false));
        s.Episodes.Remove(bad);
        edits.Reassign(s,a,[(a,3)],"S",1,"正片",false);
        check(held.Files.Single()==pending&&pending.Pending&&pending.Reason=="unknown"&&s.Episodes.Count(e=>e.Number==3)==2,
            "pending-only target never absorbs confirmed files");
        edits.Reassign(s,b,[(b,3)],"S",1,"正片",false);
        var merged=s.Episodes.Single(e=>e.Files.Contains(a));
        check(merged.Watched&&merged.Files.Contains(b)&&merged.PreferredFileId==a.Id&&commits==2,
            "genuine merge preserves existing default and watched state");
    }

    static void ExplicitLink(string tmp,Action<bool,string> check)
    {
        // A random parent starting with ED and digits can look like ending credits.
        var folder=Path.Combine(tmp,"Example");
        var a=new MediaFile{Path=Path.Combine(folder,"A - 01.mkv")};
        var b=new MediaFile{Path=Path.Combine(folder,"B - 01.mkv"),Pending=true,Reason="unknown"};
        var ep=new Episode{Number=1,Files=[a,b],PreferredFileId=a.Id,Watched=true};
        var original=new Season{Name="Old",Series="Old",Episodes=[ep],Draft="notes"};
        var dest=new Season{Series="New"};
        var state=new LibraryState{Seasons=[original,dest],History=[new(){SeasonId=original.Id,FileId=a.Id,EpisodeId=ep.Id}],
            Captures=[new(){SeasonId=original.Id,FileId=b.Id,EpisodeId=ep.Id,Path="shots/link.png"}]};
        string dir=Path.Combine(tmp,"explicit-assignment");
        var scan=new LibraryScan();
        foreach(var file in ep.Files){
            // Synthetic scan and saved version describe the same known bytes.
            file.Fingerprint=file.Id;
            scan.ExplicitFiles.Add(file.Path);
            scan.Entries[file.Path]=new(file.Path,10,1,file.Id,Parsed:MediaNames.Parse(file.Path));
        }
        using(var db=new Store(dir)){
            db.Save(state);
            var before=JsonSerializer.Serialize(state);
            try{LibraryImport.Apply(state,scan,[b.Path,a.Path],dest,()=>throw new IOException());}catch(IOException){}
            check(JsonSerializer.Serialize(state)==before&&original.Episodes.Single()==ep&&ep.Files[1]==b,"explicit import rollback");
            var result=LibraryImport.Apply(state,scan,[b.Path,a.Path],dest,()=>db.Save(state));
            check(!result.Report.Contains("待确认")&&result.Added.Single()==dest,"pending count reflects final state");
        }
        using var read=new Store(dir);
        state=read.Load();
        var target=state.Seasons.Single(s=>s.Id==dest.Id).Episodes.Single();
        check(target.Files.Count==2&&!target.Files.Any(f=>f.Pending)&&target.Watched&&target.PreferredFileId==a.Id&&
            state.History.Single().EpisodeId==target.Id&&state.Captures.Single().EpisodeId==target.Id&&
            state.Seasons.Single(s=>s.Id==original.Id).Draft=="notes","explicit import after restart");
    }
}
