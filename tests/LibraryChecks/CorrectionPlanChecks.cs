using System.Text.Json;
using AnimeDesk;

internal static class CorrectionPlanChecks
{
    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        foreach(int offset in new[]{1,-1})
        foreach(bool reverse in new[]{false,true})await Mixed(tmp,offset,reverse,check);
        Stale(tmp,check);
        Console.WriteLine("PASS mixed season scopes, complete previews, stale ownership, cancellation and retry");
    }

    static async Task Mixed(string tmp,int offset,bool reverse,Action<bool,string> check)
    {
        var directory=Path.Combine(tmp,$"mixed-{offset}-{reverse}");
        var root=Directory.CreateDirectory(Path.Combine(directory,"video")).FullName;
        var db=Path.Combine(directory,"data");
        int start=offset>0?1:2;
        var names=Enumerable.Range(start,10).Select(i=>$"Show S01E{i:00}.mkv")
            .Append("Show S02E01.mkv").Append("Other S01E01.mkv").Append($"Show S01E{start:00} [1080p].mkv").ToArray();
        foreach(var name in names)File.WriteAllText(Path.Combine(root,name),name);
        var state=new LibraryState();
        var scan=await LibraryScanner.ScanAsync(state,[root]);
        LibraryImport.Apply(state,scan,[root],null);
        var source=state.Seasons.Single(s=>s.Series=="Show"&&s.Number==1);
        var second=state.Seasons.Single(s=>s.Series=="Show"&&s.Number==2);
        var other=state.Seasons.Single(s=>s.Series=="Other");
        var first=source.Episodes.Single(e=>e.Number==start);
        var selected=first.Files.Single(f=>f.Path.Contains("[1080p]"));
        first.PreferredFileId=selected.Id;
        source.Episodes.Single(e=>e.Number==start+1).Watched=true;
        if(reverse){
            state.Seasons.Reverse();
            source.Episodes.Reverse();
            // A separate edition may have the exact same visible title and season.
            other.Series=other.Name=source.Series;
        }
        foreach(var untouched in new[]{second,other}){
            var ep=untouched.Episodes.Single();
            var cut=ep.Files.Single();
            cut.Position=42;
            ep.PreferredFileId=cut.Id;ep.Watched=true;
            untouched.Status="看完";untouched.Manual=true;
            state.History.Add(new(){SeasonId=untouched.Id,EpisodeId=ep.Id,FileId=cut.Id,Seconds=42});
            state.Captures.Add(new(){SeasonId=untouched.Id,EpisodeId=ep.Id,FileId=cut.Id,Path="shots/"+cut.Id+".png"});
        }
        var pending=new MediaFile{Path=Path.Combine(root,"uncertain.mkv"),Pending=true};
        var extra=new MediaFile{Path=Path.Combine(root,"Show SP01.mkv")};
        var outside=new MediaFile{Path=Path.Combine(root,"separate","Show S01E30.mkv")};
        source.Episodes.AddRange([new(){Number=15,Files=[pending]},new(){Number=1,Kind="特别篇",Files=[extra]},new(){Number=30,Files=[outside]}]);
        string Preserved(LibraryState lib)=>JsonSerializer.Serialize(new{
            S2=lib.Seasons.Single(s=>s.Id==second.Id),Other=lib.Seasons.Single(s=>s.Id==other.Id),
            History=lib.History.OrderBy(h=>h.Id),Shots=lib.Captures.OrderBy(c=>c.Path)
        });
        var untouchedBefore=Preserved(state);
        var before=JsonSerializer.Serialize(state);
        var input=new CorrectionPlan.Edit(source,first,selected,source.Series,1,"正片",start+offset,true,false);
        var preview=new CorrectionPlan(state,input);
        check(preview.Target==source&&preview.Moves.Count==11&&preview.Moves.All(m=>!m.Merges)&&
            preview.Moves.Any(m=>m.Path.EndsWith($"S01E{start+9:00}.mkv"))&&
            preview.Moves.All(m=>!m.Path.Contains("S02")&&!m.Path.Contains("Other")&&m.File!=pending&&m.File!=extra&&m.File!=outside),
            "all ten episodes and the second version are scoped by stable owner");
        check(JsonSerializer.Serialize(state)==before,"cancel leaves state untouched");
        var foreign=second.Episodes.Single().Files.Single();
        var refuse=new MediaEdits(state,()=>throw new Exception("unexpected save"));
        foreach(var excluded in new[]{foreign,other.Episodes.Single().Files.Single(),pending,extra,outside}){
            bool rejected=false;
            try{refuse.Reassign(source,selected,[(selected,2),(excluded,2)],source.Series,1,"正片",false);}
            catch(InvalidOperationException){rejected=true;}
            check(rejected&&before==JsonSerializer.Serialize(state),"a caller cannot bypass the preview scope");
        }
        using(var store=new Store(db)){
            store.Save(state);
            bool rolledBack=false;
            try{new MediaEdits(state,()=>throw new IOException()).Reassign(preview);}catch(IOException){rolledBack=true;}
            check(rolledBack&&JsonSerializer.Serialize(state)==before&&first.Files.Contains(selected),"failed correction fully rolls back");
            other.Rating=8;
            store.SaveEdits(state,[other]);store.Save(state);
            untouchedBefore=Preserved(state);
        }
        using(var store=new Store(db)){
            var after=store.Load();
            var s=after.Seasons.Single(season=>season.Id==source.Id);
            var ep=s.Episodes.Single(e=>e.Id==first.Id);
            var hd=ep.Files.Single(f=>f.Id==selected.Id);
            check(ep.Number==start&&Preserved(after)==untouchedBefore,"unrelated save and restart preserve original ownership");
            var retry=new CorrectionPlan(after,input with{Source=s,Episode=ep,Selected=hd});
            int commits=0;
            new MediaEdits(after,()=>{store.Save(after);commits++;}).Reassign(retry);
            check(commits==1,"retry commits once");
        }
        using var read=new Store(db);
        var saved=read.Load();
        var season=saved.Seasons.Single(s=>s.Id==source.Id);
        check(saved.Seasons.Count==3&&Preserved(saved)==untouchedBefore,"other seasons, versions, manual status, shots and history unchanged");
        check(season.Episodes.Single(e=>e.Watched).Number==start+offset+1&&
            PlaybackSelection.Next(season)?.PreferredFileId==selected.Id&&
            season.Episodes.Single(e=>e.PreferredFileId==selected.Id).Files.Count==2&&
            season.Episodes.Single(e=>e.Number==15).Files.Single().Pending,"correct shifted selection and watch flag");
        check(names.All(name=>File.ReadAllText(Path.Combine(root,name))==name),"all original files unchanged");
    }

    static void Stale(string tmp,Action<bool,string> check)
    {
        var a=new MediaFile{Path=Path.Combine(tmp,"Story S01E01.mkv")};
        var b=new MediaFile{Path=Path.Combine(tmp,"Story S01E02.mkv")};
        var one=new Episode{Number=1,Files=[a]};
        var two=new Episode{Number=2,Files=[b]};
        var s=new Season{Series="Story",Name="Story",Episodes=[one,two]};
        var target=new Season{Series="Other",Name="Other",Number=2};
        var state=new LibraryState{Seasons=[s,target]};
        var input=new CorrectionPlan.Edit(s,one,a,target.Series,2,"正片",1,true,true);
        var plan=new CorrectionPlan(state,input);
        int saves=0;
        var edits=new MediaEdits(state,()=>saves++);
        void StaleChange(Action change,Action undo){
            change();
            var snapshot=JsonSerializer.Serialize(state);
            bool rejected=false;
            try{edits.Reassign(plan);}catch(InvalidOperationException){rejected=true;}
            check(rejected&&saves==0&&snapshot==JsonSerializer.Serialize(state),"stale preview refuses to touch the new owners");
            undo();
        }
        StaleChange(()=>{s.Episodes.Remove(two);target.Episodes.Add(two);},()=>{target.Episodes.Remove(two);s.Episodes.Add(two);});
        StaleChange(()=>b.Pending=true,()=>b.Pending=false);
        StaleChange(()=>two.Number=8,()=>two.Number=2);
        StaleChange(()=>target.Episodes.Add(new(){Number=1,Files=[new()]}),()=>target.Episodes.Clear());
        StaleChange(()=>state.FolderRules.Add(new(tmp,s.Id,3)),()=>state.FolderRules.Clear());
        var old=b.Path;
        StaleChange(()=>b.Path=Path.Combine(tmp,"Story S01E07.mkv"),()=>b.Path=old);
        StaleChange(()=>state.Seasons.Remove(target),()=>state.Seasons.Add(target));
        var occupant=new MediaFile{Path="different.mkv"};
        target.Episodes.Add(new(){Number=1,Files=[occupant],PreferredFileId=occupant.Id});
        var cross=new CorrectionPlan(state,input with{Batch=false,RememberFolder=false});
        check(cross.Moves.Single().Merges&&cross.Target==target,"single explicit cross-work merge is disclosed");
        a.Position=29;s.Draft="keep me";
        edits.Reassign(cross);
        check(saves==1&&target.Episodes.Single().Files.Contains(a)&&target.Episodes.Single().PreferredFileId==occupant.Id&&
            two.Files.Single()==b&&a.Position==29&&s.Draft=="keep me","explicit move preserves untargeted files and unrelated edits");
    }
}
