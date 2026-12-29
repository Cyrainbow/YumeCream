using AnimeDesk;
using Microsoft.Data.Sqlite;
using System.IO;

static class RestoreRecordChecks
{
    // Mutate the stored payload, not the CLR objects. Initializers and serializers
    // can otherwise hide absent fields or throw before a backup is even made.
    record Case(string Name,string Path="",string Kind="season",bool Reject=false);

    public static void Run(string run,Func<string,SqliteConnection> open)
    {
        Case[] cases=[
            new("clean"),new("oldMissing"),new("nullHome","$.Prefs.HomeRows","library"),
            new("nullIntervals","$.Episodes[0].Files[0].Played"),new("nullMeta","$.Metadata"),
            new("nullCast","$.Metadata.Cast"),new("nullRelated","$.Metadata.Related"),
            new("nullCandidate","$.Metadata.Related[#]"),new("nullTagsItem","$.Tags[#]"),
            new("nullDraft","$.Draft"),new("nullReview","$.Review"),new("nullName","$.Name",Reject:true),
            new("nullSummary","$.Summary"),new("nullCover","$.Cover"),new("nullAliases","$.Aliases"),
            new("nullCollectionsItem","$.Collections[#]"),new("nullGenre","$.Genres[#]"),
            new("nullSeasonList","$.Episodes",Reject:true),new("nullSeason","$.Episodes[#]",Reject:true),
            new("nullWatch","$.SeasonId","session"),new("nullFilters","$.Prefs.Filters","library"),
            new("nullHomeItem","$.Prefs.HomeRows[#]","library"),new("nullFavoritePath","$.Path","capture"),
            new("nullStartup","$.Prefs.StartupPage","library"),new("nullHistoryFile","$.FileId","session"),
            new("nullChapters","$.Metadata.Chapters"),new("nullChapter","$.Metadata.Chapters[#]"),
            new("nullActor","$.Metadata.Cast[#]"),new("nullPicture","$.Metadata.Cast[0].Picture"),
            new("nullChapterName","$.Metadata.Chapters[0].Name"),new("nullRelatedName","$.Metadata.Related[0].Name"),
            new("nullDate","$.Metadata.Date"),new("nullOnlineGenres","$.Metadata.Genres"),
            new("nullOnlineAlias","$.Metadata.Aliases[#]"),new("nullLocks","$.Locked",Reject:true),
            new("nullFile","$.Episodes[0].Files[#]",Reject:true),new("nullFiles","$.Episodes[0].Files",Reject:true),
            new("nullPath","$.Episodes[0].Files[0].Path",Reject:true),
            new("nullTags","$.Tags"),new("nullGenres","$.Genres"),new("nullCollections","$.Collections"),
            new("nullRule","$.FolderRules[#]","library",true),new("nullRoot","$.Roots[#]","library",true),
            new("nullIgnored","$.IgnoredPaths[#]","library",true),new("nestedSeason","$.Seasons","library",true),
            new("nullActiveDraft","$.Draft")
        ];
        List<string> failures=[];
        foreach(var test in cases){
            try{Exercise(Path.Combine(run,test.Name),test,open);}
            catch(Exception ex){failures.Add(test.Name+" "+ex.GetType().Name+" "+ex.Message);}
        }
        if(failures.Count!=0)throw new Exception(string.Join(Environment.NewLine,failures));
        Console.WriteLine($"PASS {cases.Length} stored record variants through direct load, preview, restore, save and reopen ({cases.Count(c=>c.Reject)} rejected safely)");
    }

    static LibraryState Seed()=>new(){
        Prefs=new(){Offline=true,Collapsed=true,HomeRows=["我的收藏"],Filters=new(){{"年份","2025"}}},
        Seasons=[new(){
            Id="s",Name="保留",Series="保留",Favorite=true,Rating=8,Review="评价",Draft="草稿",DraftActive=true,
            BangumiId=1,Locked=[nameof(Season.Name)],Tags=["旅行"],Genres=["动画"],Collections=["收藏"],Aliases=["Example"],
            Metadata=new(){Id=1,Date="2025-01-01",Aliases=["Alias"],Genres=["Genre"],Related=[new(2,"Next","续集",true)],
                Cast=[new("Character","Main","Actor","Summary","")],Chapters=[new(1,1,"Episode","2025-01-01","Intro")]},
            Episodes=[new(){Id="e",Number=1,Watched=true,PreferredFileId="cut",
                Files=[new(){Id="cut",Path="sample.mkv",Position=84,Duration=180,Played=[new(0,30)]}]}]
        }],
        History=[new(){Id="h",SeasonId="s",EpisodeId="e",FileId="cut",Seconds=59,Position=84}],
        Captures=[new(){SeasonId="s",EpisodeId="e",FileId="cut",Position=84,Path="shots/keep.png",Favorite=true}]
    };

    static void Exercise(string source,Case test,Func<string,SqliteConnection> open)
    {
        string zip=source+".zip",copy=source+"-copy";
        using(var store=new Store(source)){
            var seed=Seed();
            if(test.Name=="nullDraft")seed.Seasons[0].DraftActive=false;
            store.Save(seed);
            if(test.Name!="clean"){
                using var db=open(source);
                using var change=db.CreateCommand();
                if(test.Name=="oldMissing")
                    change.CommandText="UPDATE records SET payload=json_remove(payload,'$.Metadata','$.Draft','$.DraftActive','$.Prefs.HomeRows','$.Prefs.Filters','$.Episodes[0].Files[0].Played')";
                else if(test.Name=="nestedSeason")
                    change.CommandText="UPDATE records SET payload=json_set(payload,'$.Seasons',json('[null]')) WHERE kind='library'";
                else{
                    change.CommandText="UPDATE records SET payload=json_set(payload,$path,NULL) WHERE kind=$kind";
                    change.Parameters.AddWithValue("$path",test.Path);
                    change.Parameters.AddWithValue("$kind",test.Kind);
                }
                Check(change.ExecuteNonQuery()>0,"fixture");
            }
            store.Backup(zip);
            if(test.Reject)Reject(()=>store.Load());
            else Verify(store.Load(),test.Name);
        }
        using(var receiver=new Store(copy)){
            receiver.Save(new(){Seasons=[new(){Id="old",Name="原档案",Rating=9,Review="原评价"}]});
            if(test.Reject){
                Reject(()=>receiver.Preview(zip));
                Reject(()=>receiver.Restore(zip));
            }else{
                Check(receiver.Preview(zip).StartsWith("含 1 季、1 条历史、1 张截图"),"preview");
                if(test.Name=="nullDraft")Interrupt(receiver,zip,copy,open);
                Verify(receiver.Restore(zip),test.Name);
            }
        }
        using(var reopened=new Store(copy)){
            var state=reopened.Load();
            Confirm(state);
            state.Prefs.Private=true;
            reopened.Save(state);
        }
        using var next=new Store(copy);
        var persisted=next.LoadForStartup(out bool deferred);
        Check(!deferred,"startup");
        Check(persisted.Prefs.Private,"unrelated save");
        Confirm(persisted);

        void Confirm(LibraryState state)
        {
            if(test.Reject)Check(state.Seasons is [{Id:"old",Name:"原档案",Rating:9,Review:"原评价"}],"original lost");
            else Verify(state,test.Name);
        }
    }

    // Interrupt a restore after decoding the null draft. Neither an unrelated
    // save nor a restart may bring the incoming season back before a retry.
    static void Interrupt(Store receiver,string zip,string copy,Func<string,SqliteConnection> open)
    {
        using(var db=open(copy)){
            using var cmd=db.CreateCommand();
            cmd.CommandText="CREATE TRIGGER stop_restore BEFORE INSERT ON records WHEN NEW.kind='season' BEGIN SELECT RAISE(ABORT,'restore interrupted'); END";
            cmd.ExecuteNonQuery();
            try{receiver.Restore(zip);throw new Exception("restore did not abort");}
            catch(SqliteException ex)when(ex.SqliteErrorCode==19){}
            cmd.CommandText="DROP TRIGGER stop_restore";
            cmd.ExecuteNonQuery();
        }
        var old=receiver.Load();
        old.Prefs.Private=true;
        receiver.Save(old);
        using var reader=new Store(copy);
        Check(reader.Load() is {Prefs.Private:true,Seasons:[{Id:"old",Rating:9,Review:"原评价"}],History:[],Captures:[]},"restore rollback");
    }

    static void Verify(LibraryState state,string name)
    {
        var p=state.Prefs;
        Check(p.Offline&&p.Collapsed&&p.StartupPage=="首页"&&p.HomeRows.All(row=>row!=null)&&
            (name is "oldMissing" or "nullHome"?p.HomeRows.Count==2:p.HomeRows is ["我的收藏"])&&
            (name is "oldMissing" or "nullFilters"?p.Filters.Count==0:p.Filters["年份"]=="2025"),"prefs");
        var s=state.Seasons.Single();
        Check(s is {Id:"s",Name:"保留",Favorite:true,Rating:8,BangumiId:1,Summary:not null,Cover:not null}&&s.Locked.Contains(nameof(Season.Name)),"season");
        Check(s.Review==(name=="nullReview"?"":"评价")&&s.Draft==(name is "nullDraft" or "nullActiveDraft" or "oldMissing"?"":"草稿")&&
            s.DraftActive==(name is not ("oldMissing" or "nullDraft")),"review/draft");
        Check((name=="nullTags"?s.Tags.Count==0:s.Tags is ["旅行"])&&
            (name=="nullGenres"?s.Genres.Count==0:s.Genres is ["动画"])&&
            (name=="nullCollections"?s.Collections.Count==0:s.Collections is ["收藏"])&&
            (name=="nullAliases"?s.Aliases.Count==0:s.Aliases is ["Example"]),"lists");
        Check(s.Episodes is [{Id:"e",Watched:true,PreferredFileId:"cut",Files:[{Id:"cut",Position:84,Played:not null}]}],"playback");
        Check(state.History is [{Id:"h",Seconds:59,Position:84,EpisodeId:"e"}]&&state.History[0].SeasonId==(name=="nullWatch"?"":"s")&&
            state.History[0].FileId==(name=="nullHistoryFile"?"":"cut"),"history");
        Check(state.Captures is [{Favorite:true,Position:84,FileId:"cut"}]&&state.Captures[0].Path==(name=="nullFavoritePath"?"":"shots/keep.png"),"capture");
        var m=s.Metadata;
        if(name is "oldMissing" or "nullMeta"){
            Check(m is {Id:0,Related:[],Cast:[],Chapters:[]},"missing snapshot");
            return;
        }
        Check(m.Id==1&&m.Year==(name=="nullDate"?0:2025)&&m.Aliases is ["Alias"]&&
            (name=="nullOnlineGenres"?m.Genres.Count==0:m.Genres is ["Genre"]),"snapshot");
        Check(name=="nullRelated"?m.Related.Count==0:m.Related is [{Id:2,Name:not null,Type:"续集"}],"relations");
        Check(name=="nullCast"?m.Cast.Count==0:m.Cast is [{Actors:"Actor",Picture:not null}],"cast");
        Check(name=="nullChapters"?m.Chapters.Count==0:m.Chapters is [{Episode:1,Name:not null,Summary:"Intro"}],"chapters");
    }

    static void Reject(Action action)
    {
        try{action();}
        catch(InvalidDataException){return;}
        throw new Exception("damaged record accepted");
    }
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
}
