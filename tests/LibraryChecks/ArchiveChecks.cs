using System.Text.Json;
using Microsoft.Data.Sqlite;
using AnimeDesk;

internal static class ArchiveChecks
{
    internal static void Run(string tmp,Action<bool,string> check)
    {
        void Case(string name,Action<ArchiveEdits,ProfilePreferences,LibraryState> change,Func<LibraryState,bool> committed)
        {
            var dir=Path.Combine(tmp,"edits-"+name);
            ArchiveEdits Edits(LibraryState data,Action save)=>new(data,save,
                id=>GalleryFiles.RequireRelease(dir,new GalleryArchive(data.Captures,save,data.Gallery),id));
            Directory.CreateDirectory(dir);
            var media=new[]{"原片.mkv","原片.ass","原截图.png","旧封面.png","现有备份.zip"};
            foreach(var path in media)File.WriteAllText(Path.Combine(dir,path),"original");
            var file=new MediaFile{Path=Path.Combine(dir,media[0]),Position=24,Fingerprint="first"};
            var episode=new Episode{Files=[file],PreferredFileId=file.Id,Watched=true};
            var season=new Season{Name="原名",Series="旧系列",Locked=["Year"],Tags=["旧标签"],Collections=["蓝","橙"],
                Cover=media[3],SeasonDecision=new("prev","前名",1,true),Episodes=[episode]};
            var other=new Season{Name="旁支",Collections=["蓝"]};
            var history=new WatchSession{SeasonId=season.Id,FileId=file.Id,EpisodeId=episode.Id,Seconds=14};
            var shot=new Capture{SeasonId=season.Id,EpisodeId=episode.Id,FileId=file.Id,Path=media[2],Favorite=true};
            var root=new FolderBinding(dir,season.Id,0);
            var state=new LibraryState{Seasons=[season,other],History=[history,new(){SeasonId=other.Id,Seconds=42}],
                Captures=[shot],FolderRules=[root],Roots=[dir]};
            state.Prefs=new(){Theme="深灰",Hero="指定图片",HeroId=season.Id,HeroImage=media[3],Private=true,Collapsed=true,
                UiZoomPercent=140,HomeRows=["最近添加"],BackupFolder=dir};
            var oldLists=(season.Tags,season.Locked,season.Collections,state.History,state.Captures,state.FolderRules,state.IgnoredPaths);
            string before;
            using(var db=new Store(dir)){
                db.Save(state);
                other.DraftActive=true;
                other.Draft="还没保存的评价";
                before=JsonSerializer.Serialize(state);
                void Unchanged(string phase){
                    check(JsonSerializer.Serialize(state)==before,name+" preserves all values "+phase);
                    check(state.Seasons[0]==season&&season.Episodes[0]==episode&&episode.Files[0]==file&&state.History[0]==history&&
                        state.Captures.Single()==shot&&ReferenceEquals(state.FolderRules[0],root)&&
                        oldLists==(season.Tags,season.Locked,season.Collections,state.History,state.Captures,state.FolderRules,state.IgnoredPaths),
                        name+" preserves owners "+phase);
                }
                // First fail in the save callback. Then abort a real SQL write,
                // including cases in which DELETE statements already ran.
                void Fail()=>throw new IOException("simulated write failure");
                try{change(Edits(state,Fail),new(state.Prefs,Fail),state);throw new Exception(name+" expected IO failure");}
                catch(IOException){}
                Unchanged("IO");
                using var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                    DataSource=Path.Combine(dir,"library.sqlite3"),Pooling=false}.ToString());
                connection.Open();
                using var cmd=connection.CreateCommand();
                cmd.CommandText="CREATE TRIGGER fail_write BEFORE INSERT ON records BEGIN SELECT RAISE(ABORT,'archive fault'); END";
                cmd.ExecuteNonQuery();
                void Persist()=>db.Save(state);
                try{change(Edits(state,Persist),new(state.Prefs,Persist),state);throw new Exception(name+" expected SQLite failure");}
                catch(SqliteException ex)when(ex.Message.Contains("archive fault")){}
                Unchanged("SQLite");
                cmd.CommandText="DROP TRIGGER fail_write";cmd.ExecuteNonQuery();
                // Another legitimate action and the next full save must not
                // resurrect the failed edit or discard an unrelated draft.
                other.Rating=7;
                file.Position=45;
                db.SavePlayback(season,history);
                db.SaveEdits(state,[other]);
                db.Save(state);
                before=JsonSerializer.Serialize(state);
            }
            using(var db=new Store(dir)){
                var after=db.Load();
                check(JsonSerializer.Serialize(after)==before,name+" unchanged on restart after unrelated save");
                int writes=0;
                void Persist(){writes++;db.Save(after);}
                change(Edits(after,Persist),new(after.Prefs,Persist),after);
                check(writes==1&&committed(after),name+" one explicit retry");
                db.Save(after);
            }
            using(var db=new Store(dir)){
                var after=db.Load();
                var preserved=after.Seasons.Single(s=>s.Id==other.Id);
                check(committed(after)&&preserved.Rating==7&&preserved.DraftActive&&preserved.Draft==other.Draft&&
                    (name=="delete"||after.Seasons[0].Episodes.Single().Files.Single().Position==45),name+" durable on second restart");
            }
            check(media.All(p=>File.ReadAllText(Path.Combine(dir,p))=="original"),name+" never changes media or backup");
        }

        Case("delete",(a,_,s)=>a.Delete(s.Seasons[0]),s=>s.Seasons.Count==1&&s.History.Count==1&&s.Captures.Count==0&&
            s.IgnoredPaths.Count==1&&s.FolderRules.Count==0&&s.Prefs.HeroId=="");
        Case("edit",(a,_,s)=>a.Edit(s.Seasons[0],SeasonDetails.Read(s.Seasons[0]) with {
            Name="新名",Series="新系列",Number=3,Tags=["新标签"],Aliases=["新别名"],Summary="摘要",Genres=["动画"],Total=12,Finished=true}),
            s=>s.Seasons[0] is {Name:"新名",Number:3,SeasonDecision:null,ImportSource.Series:"旧系列",Tags:["新标签"]} season&&
                season.Locked.SetEquals(["Year","Name","Aliases","Summary","Genres","Total","Finished"]));
        Case("add",(a,_,_)=>a.Edit(null,new("新档","新系列",1,12,0,false,"",[],[],[],[])),
            s=>s.Seasons.Count==3&&s.Seasons.Count(x=>x.Name=="新档")==1);
        Case("history",(a,_,s)=>a.RemoveHistory(s.History[0]),s=>s.History.Count==1&&s.History.Single().Seconds==42);
        Case("clear",(a,_,_)=>a.ClearHistory(),s=>s.History.Count==0);
        Case("collection",(a,_,_)=>a.RenameCollection("蓝","橙"),s=>s.Seasons.All(x=>x.Collections.SequenceEqual(["橙"])));
        Case("remove-collection",(a,_,_)=>a.RenameCollection("蓝",""),s=>s.Seasons.All(x=>!x.Collections.Contains("蓝")));
        Case("cover",(a,_,s)=>a.SetArtwork(s.Seasons[0],"art.png",false),s=>s.Seasons[0].Cover=="art.png"&&s.Seasons[0].Locked.Contains("Cover"));
        Case("background",(a,_,s)=>a.SetArtwork(s.Seasons[0],"art.png",true),s=>s.Seasons[0].Background=="art.png"&&s.Prefs.Hero=="指定图片");
        Case("hero",(a,_,s)=>a.SetArtwork(s.Seasons[0],s.Captures[0].Path,true,true),
            s=>s.Prefs.Hero=="指定作品"&&s.Prefs.HeroId==s.Seasons[0].Id&&s.Seasons[0].Background==s.Captures[0].Path);
        Case("privacy",(_,p,_)=>p.Privacy(false),s=>!s.Prefs.Private);
        Case("player",(_,p,_)=>p.External("local.exe"),s=>s.Prefs.External=="local.exe");
        Case("backups",(_,p,_)=>p.BackupFolder(""),s=>s.Prefs.BackupFolder=="");
        Case("appearance",(_,p,_)=>p.ResetAppearance(),s=>s.Prefs is {Hero:"最近观看",Theme:"跟随系统",Collapsed:false,UiZoomPercent:100});
        Case("home-image",(_,p,_)=>p.HomeImage("new.png"),s=>s.Prefs.HeroImage=="new.png");
        var target=new Season{Name="目标"};
        var retained=new Season{Name="保留"};
        var concurrent=new LibraryState{Seasons=[target,retained]};
        for(int i=0;i<9;i++)concurrent.History.Add(new(){SeasonId=i%2==0?target.Id:retained.Id,Seconds=i+1});
        var rows=concurrent.History;
        var expected=rows.ToList();
        var appended=new WatchSession{SeasonId=retained.Id,Seconds=10};
        var failure=new ArchiveEdits(concurrent,()=>{
            concurrent.History.Add(appended);
            retained.Draft="当前评价";
            throw new IOException();
        });
        try{failure.Delete(target);}catch(IOException){}
        check(concurrent.History==rows&&rows.SequenceEqual(expected.Append(appended))&&retained.Draft=="当前评价",
            "delete restores interleaved history and preserves concurrently appended session");
        var live=new Season{Name="旧标题",Series="系列",Genres=["旧类型"],Summary="第一行\n第二行"};
        var baseline=SeasonDetails.Read(live) with{Genres=[..live.Genres],Summary="第一行\r\n第二行"};
        var form=baseline with{Tags=["手改"],Year=2020};
        live.Name="联网标题";live.Total=12;live.Year=2021;live.Genres.Add("更新");live.Summary="新简介";
        var editor=new ArchiveEdits(new(){Seasons=[live]},()=>{});
        editor.Edit(live,form.Merge(baseline,live));
        check(live.Name=="联网标题"&&live.Total==12&&live.Genres.Count==2&&live.Summary=="新简介"&&
            live.Tags.Single()=="手改"&&live.Year==2020&&live.Locked.SetEquals(["Year"]),
            "late metadata survives tag-only fields and locks only explicit edits");
        Console.WriteLine("PASS 15 archive operations, IO and SQLite faults, two restarts each");
    }
}
