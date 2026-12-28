using System.Text.Json;
using AnimeDesk;

static class FolderConflictChecks
{
    static string Alias(string folder)=>folder.ToUpperInvariant().Replace('\\','/')+"/./";

    static bool Conflict(Action change)
    {
        try{change();return false;}
        catch(InvalidOperationException ex){return ex.Message.Contains("规则冲突");}
    }

    static LibraryState Pair(string first,string second)
    {
        Season Show(string name,string path)=>new(){Name=name,Series=name,Episodes=[new(){
            Number=2,Watched=true,Files=[new(){Path=Path.Combine(path,name+" S01E01.mkv"),Position=17}]
        }]};
        var one=Show("One",first);
        var two=Show("Two",second);
        return new(){Seasons=[one,two],Roots=[Alias(first),Alias(second)],
            FolderRules=[new(Alias(first),one.Id,0),new(second,two.Id,5)]};
    }

    internal static async Task Run(string temporary,Action<bool,string> check)
    {
        string home=Directory.CreateDirectory(Path.Combine(temporary,"folder-rules")).FullName;
        string first=Path.Combine(home,"A");
        string second=Path.Combine(home,"B");
        foreach(bool reverse in new[]{false,true}){
            foreach(bool child in new[]{false,true}){
                foreach(bool offsetOnly in new[]{false,true}){
                    var state=Pair(first,second);
                    if(child)state.FolderRules=state.FolderRules.Select(r=>r with{Folder=Alias(Path.Combine(r.Folder,"Sub"))}).ToList();
                    if(offsetOnly)state.FolderRules[1]=state.FolderRules[1] with{SeasonId=state.Seasons[0].Id};
                    if(reverse)state.FolderRules.Reverse();
                    var before=JsonSerializer.Serialize(state);
                    var saveCount=0;
                    var edits=new MediaEdits(state,()=>saveCount++);
                    bool preview=Conflict(()=>LibraryScanner.PreviewRoot(state,first,Alias(second)));
                    bool commit=Conflict(()=>edits.MoveRoot(first,Alias(second)));
                    check(preview&&commit&&saveCount==0&&JsonSerializer.Serialize(state)==before,
                        $"conflicting migration blocked reverse={reverse} child={child} offsetOnly={offsetOnly}");
                }
            }
            await Legacy(Path.Combine(home,reverse?"reversed":"original"),reverse,check);
        }
        var library=Pair(first,second);
        var one=library.Seasons[0];
        var file=one.Episodes.Single().Files.Single();
        var rules=library.FolderRules;
        rules[1]=rules[1] with{SeasonId=one.Id,Offset=0};
        var untouched=Path.Combine(home,"B-extra");
        rules.Add(new(untouched,one.Id,2));
        rules.Add(new(untouched,library.Seasons[1].Id,3));
        string previewText=LibraryScanner.PreviewRoot(library,first,second);
        check(previewText.Contains("1 个视频")&&rules.Count==4,"preview treats equal bindings as one without editing");
        rules[1]=rules[1] with{Offset=1};
        check(Conflict(()=>LibraryScanner.MoveRoot(library,first,second)),"commit rechecks post-preview conflict");
        rules[1]=rules[1] with{Offset=0};
        bool same=false;
        try{LibraryScanner.PreviewRoot(library,Alias(first),first);}
        catch(ArgumentException){same=true;}
        check(same,"normalized identical source and destination rejected");

        string db=Path.Combine(home,"migration-db");
        var beforeMove=JsonSerializer.Serialize(library);
        var roots=library.Roots;
        var failed=new MediaEdits(library,()=>throw new IOException("simulated migration save failure"));
        bool rolledBack=false;
        try{failed.MoveRoot(first,second);}catch(IOException){rolledBack=true;}
        check(rolledBack&&library.FolderRules==rules&&library.Roots==roots&&JsonSerializer.Serialize(library)==beforeMove&&
            one.Episodes.Single().Files.Single()==file,"failed move restores files, memberships and duplicates");
        library.Prefs.Offline=true;
        using(var store=new Store(db))store.Save(library);
        using(var store=new Store(db)){
            library=store.Load();
            check(library.Prefs.Offline&&library.FolderRules.SequenceEqual(rules)&&library.Roots.SequenceEqual(roots)&&
                library.Seasons[0].Episodes.Single().Files.Single().Path==file.Path,"unrelated save and restart retain original roots");
            new MediaEdits(library,()=>store.Save(library)).MoveRoot(first,second);
        }
        using(var store=new Store(db)){
            library=store.Load();
            var single=library.FolderRules.Single(r=>LibraryScanner.SameFolder(r.Folder,second));
            check(single.SeasonId==one.Id&&single.Offset==0&&library.Roots.Count==1&&library.FolderRules.Count==3&&
                library.FolderRules.Count(r=>r.Folder==untouched)==2&&
                library.Seasons[0].Episodes.Single().Files.Single().Path==Path.Combine(second,Path.GetFileName(file.Path)),
                "retry merges equal projected rules once and keeps unrelated legacy rules");
        }
        Console.WriteLine("Folder rules exercised both orders, nested paths, legacy rescans and migration recovery.");
    }

    static async Task Legacy(string directory,bool reverse,Action<bool,string> check)
    {
        var a=Directory.CreateDirectory(Path.Combine(directory,"A")).FullName;
        var b=Directory.CreateDirectory(Path.Combine(directory,"B")).FullName;
        var library=Pair(a,b);
        var one=library.Seasons[0];
        var two=library.Seasons[1];
        library.FolderRules[0]=library.FolderRules[0] with{Folder=Alias(b)};
        if(reverse)library.FolderRules.Reverse();
        var existing=two.Episodes.Single().Files.Single();
        File.WriteAllText(existing.Path,"existing video");
        // This control is a verified existing version, unlike the separate
        // no-sample cases covered by LegacyFingerprintChecks.
        existing.Fingerprint=(await LibraryScanner.ScanAsync(library,[existing.Path])).Entries[existing.Path].Fingerprint;
        string Video(int i){
            var path=Path.Combine(b,$"One S01E{i:00}.mkv");
            File.WriteAllText(path,"new video "+i);
            return path;
        }
        var path=Video(2);
        // A previously watched cut at a different path has the same sampled
        // signature. Conflicting folder rules still require confirmation.
        var missing=one.Episodes.Single().Files.Single();
        missing.Problem="本地视频文件不存在";
        missing.Fingerprint=(await LibraryScanner.ScanAsync(library,[path])).Entries[path].Fingerprint;
        string priorPath=missing.Path;
        var db=Path.Combine(directory,"legacy-db");
        using(var store=new Store(db)){
            var session=new ImportSession(library,()=>store.Save(library));
            await session.Run([b],false,null,false);
            var pending=library.Seasons.Single(s=>s!=one&&s!=two).Episodes.Single();
            check(pending.Number==2&&!pending.Watched&&pending.Files.Single() is {Pending:true,Position:0} f&&
                f.Path==path&&f.Reason.Contains("规则冲突")&&library.Roots.Count==2,"legacy conflict never selects a season or offset");
            check(one.Episodes.Single().Files.Count==1&&two.Episodes.Single().Files.Single()==existing&&
                two.Episodes.Single().Watched&&existing.Position==17,"legacy conflict preserves existing cuts and completion");
            check(missing.Path==priorPath&&missing.Position==17&&missing.Problem!="",
                "a conflicting folder prevents a fingerprint-only move from a watched season");
            await session.Run([b],false,null,false);
            check(library.Seasons.Count==3&&pending.Files.Count==1,"same conflict rescan is idempotent");
        }
        using(var store=new Store(db)){
            library=store.Load();
            Video(3);
            var session=new ImportSession(library,()=>store.Save(library));
            await session.Run([b],false,null,false);
            var review=library.Seasons.Single(s=>s.Id!=one.Id&&s.Id!=two.Id);
            check(review.Episodes.Count==2&&review.Episodes.All(e=>e.Files.Single().Pending&&!e.Watched),
                "restart groups new conflicts without attaching to unrelated library entries");
            var previous=library.FolderRules.ToArray();
            try{new MediaEdits(library,()=>throw new IOException()).Unbind(b);}catch(IOException){}
            check(library.FolderRules.SequenceEqual(previous),"failed reset restores both normalized bindings");
            var edits=new MediaEdits(library,()=>store.Save(library));
            var file=review.Episodes.SelectMany(e=>e.Files).Single(f=>f.Path==path);
            edits.Reassign(review,file,[(file,4)],"Two",1,"正片",true);
            check(library.FolderRules.Single()==new FolderBinding(b,two.Id,2)&&!file.Pending,"rebind supersedes all conflicting aliases");
            library.FolderRules.Add(new(Alias(b),two.Id,2));
            var next=Video(4);
            await session.Run([b],false,null,false);
            check(library.Seasons.Single(s=>s.Id==two.Id).Episodes.Any(e=>e.Number==6&&e.Files.Any(f=>f.Path==next&&!f.Pending)),
                "equivalent legacy aliases apply the corrected offset only once");
            edits.Unbind(Alias(b));
            check(library.FolderRules.Count==0,"forget accepts alternate spelling");
        }
    }
}
