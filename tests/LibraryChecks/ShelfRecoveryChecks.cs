using AnimeDesk;
using Microsoft.Data.Sqlite;
using System.Globalization;

internal static class ShelfRecoveryChecks
{
    internal static async Task Run(string temporary,Action<bool,string> check)
    {
        var folder=Path.Combine(temporary,"shelf-repair");
        var high=new Season{Name="A",Rating=9,Score=7.5,Status="在看",Favorite=true,Review="保留"};
        var low=new Season{Name="B",Rating=6,Score=6.5,Status="在看",Favorite=true};
        var other=new Season{Name="C",Rating=9,Score=9,Status="看完",Favorite=true};
        var all=new ShelfQuery(false,"",_=>0);
        var hearts=new ShelfQuery(true,"",_=>0);
        Season[] seasons=[high,low,other];
        var prefs=new Settings{Group=false,Offline=true};
        string Selected(ShelfQuery shelf)=>string.Concat(shelf.Select(seasons,"",prefs).Select(s=>s.Name).Order());
        foreach(var field in new[]{"个人评分","公共评分"})
            foreach(string? invalid in new string?[]{null,""," ","oops","NaN","Infinity","-Infinity","-1","10.1","7,5","1e2","5,000"}){
                prefs.Filters=new(){["状态"]="在看",[field]=invalid!};
                try{check(Selected(all)=="AB"&&Selected(hearts)=="AB","ignore broken "+field+" "+(invalid??"null"));}
                catch(Exception ex)when(ex is FormatException or ArgumentNullException or OverflowException){
                    check(false,"malformed "+field+" raised "+ex.GetType().Name);
                }
            }
        foreach(var field in new[]{"状态","年份","完结","收藏","本地视频","未来选项"}){
            prefs.Filters=new(){["公共评分"]="7.5",[field]="未知"};
            check(Selected(all)=="AC","unknown value has no alternative meaning "+field);
        }
        prefs.Filters=new(){["状态"]="在看",["标签"]=null!,["类型"]=" ",["清晰度"]=""};
        check(Selected(all)=="AB","empty dynamic filters ignored");
        high.Year=2024;
        prefs.Filters=new(){["年份"]="02024"};
        check(Selected(all)=="A"&&ShelfQuery.Draft(prefs.Filters)["年份"]=="2024"&&prefs.Filters["年份"]=="02024",
            "legacy year normalizes for matching and the editor without changing stored data");
        var culture=CultureInfo.CurrentCulture;
        try{
            CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("fr-FR");
            prefs.Filters=new(){["公共评分"]="7.5",["状态"]="在看"};
            check(Selected(all)=="A"&&Selected(hearts)=="A","fractional threshold uses persisted culture");
        }finally{CultureInfo.CurrentCulture=culture;}
        prefs.Filters["本地视频"]="未知";
        prefs.Filters["个人评分"]="NaN";
        check(all.ActiveCount(prefs.Filters)==2&&ShelfQuery.Draft(prefs.Filters).Count==2&&prefs.Filters.Count==4,
            "the form and active badge ignore damaged values without writing to the profile");
        var unchanged=prefs.Filters;
        int attempts=0;
        try{
            new ShelfPreferences(prefs,()=>throw new InvalidOperationException()).SaveImport(()=>{attempts++;throw new IOException();});
            check(false,"failed I/O must surface");
        }catch(IOException){}
        check(attempts==1&&prefs.Filters==unchanged&&unchanged.Count==4,"I/O failure rolls filter edit back");
        using(var seed=new Store(folder))seed.Save(new(){Seasons=[..seasons],Prefs=prefs});
        foreach(var (json,expected) in new (string? Header,string Expected)[]{
            (null,"ABC"),("null","ABC"),
            ("{\"状态\":\"在看\",\"个人评分\":\"oops\",\"公共评分\":\"7.5\",\"标签\":null}","A"),
            ("{\"状态\":\"在看\",\"个人评分\":[],\"公共评分\":\"7.5\",\"标签\":{\"bad\":1}}","A"),
            ("[]","ABC")
        }){
            using(var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=Path.Combine(folder,"library.sqlite3"),Pooling=false}.ToString())){
                connection.Open();
                using var patch=connection.CreateCommand();
                patch.CommandText="UPDATE records SET payload="+(json==null?"json_remove(payload,'$.Prefs.Filters')":
                    "json_set(payload,'$.Prefs.Filters',json($filters))")+" WHERE kind='library'";
                if(json!=null)patch.Parameters.AddWithValue("$filters",json);
                check(patch.ExecuteNonQuery()==1,"legacy shelf fixture");
            }
            for(int pass=0;pass<2;pass++){
                using var reader=new Store(folder);
                LibraryState state;
                try{state=reader.Load();}
                catch(System.Text.Json.JsonException){check(false,"invalid filter shape should not hide the profile");break;}
                prefs=state.Prefs;
                try{
                    check(prefs.Filters!=null&&Selected(all)==expected&&Selected(hearts)==expected&&
                        prefs.Offline&&state.Seasons.Single(s=>s.Id==high.Id).Review=="保留","legacy filters and unrelated data "+pass);
                }catch(FormatException){check(false,"malformed persisted score");}
                if(pass==0){prefs.Collapsed=!prefs.Collapsed;reader.Save(state);}
            }
        }

        // A bad filter must not turn off validation for unrelated fields.
        using(var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(folder,"library.sqlite3"),Pooling=false}.ToString())){
            connection.Open();
            using var patch=connection.CreateCommand();
            patch.CommandText="UPDATE records SET payload=json_set(payload,'$.Prefs.Filters',json('[]'),'$.Roots',null) WHERE kind='library'";
            patch.ExecuteNonQuery();
        }
        using(var reader=new Store(folder)){
            try{reader.Load();check(false,"invalid root collection must still fail");}
            catch(InvalidDataException){check(true,"filter repair keeps header validation");}
        }
        await ImportModes(temporary,check);
    }

    static async Task ImportModes(string temporary,Action<bool,string> check)
    {
        var root=Directory.CreateDirectory(Path.Combine(temporary,"shelf-media")).FullName;
        var db=Path.Combine(temporary,"shelf-modes");
        File.WriteAllText(Path.Combine(root,"Shelf S01E01.mkv"),"synthetic one");
        using var store=new Store(db);
        var state=store.Load();
        var filters=state.Prefs.Filters;
        filters.Add("状态","未标记");
        int writes=0,manual=0;
        void Save(){writes++;store.Save(state);}
        var prefs=new ShelfPreferences(state.Prefs,()=>throw new InvalidOperationException("unexpected delayed write"));
        var session=new ImportSession(state,Save,saveManual:()=>{manual++;prefs.SaveImport(Save);});
        await session.Run([root],true,null,false);
        check(manual==0&&writes==1&&state.Prefs.Filters==filters&&filters.Count==1,"background discovery retains filters");
        await session.Run([root],true,null,false);
        check(manual==0&&writes==1,"unchanged automatic scan never queues another write");
        var season=state.Seasons.Single();
        var next=Path.Combine(root,"Shelf S01E02.mkv");
        File.WriteAllText(next,"synthetic two");
        var preview=await session.PreviewLink([next],season);
        check(manual==0&&writes==1&&state.Prefs.Filters==filters,"link preview and dismissal are read-only");
        await session.Run([next],false,season,false,preview);
        using(var read=new Store(db))
            check(manual==0&&writes==2&&state.Prefs.Filters==filters&&read.Load().Prefs.Filters.Count==1,
                "explicit season link keeps filters after restart");
        await session.Run([],false,null,true);
        using(var read=new Store(db))
            check(manual==1&&writes==3&&read.Load().Prefs.Filters.Count==0,
                "active rescan commits the same one-step reset as manual import");
    }
}
