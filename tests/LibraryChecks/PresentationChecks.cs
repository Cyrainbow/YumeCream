using AnimeDesk;

static class PresentationChecks
{
    internal static async Task Run(string temporary,Action<bool,string> check)
    {
        QueryChecks.Run(check);
        var file=new MediaFile{Position=42,Played=[new(0,42)],EndedNaturally=true};
        var episode=new Episode{Number=1,Files=[file],Watched=true};
        var season=new Season{Episodes=[episode],Status="看完",Manual=true,Review="原文",Rating=8};
        var route=new NavigationState();
        route.Initialize("番剧库");
        check(route.Intent==0,"initial page leaves startup resume eligible");
        route.Query="星海";
        route.ShelfLimit=70;
        route.Open(season,"我的评价",230);
        route.Open(season,"资料",10);
        check(route.Back()==230&&route.Detail==null&&route.Query=="星海"&&route.ShelfLimit==70,"back from nested details");
        route.Navigate("历史");
        check(route.ShelfLimit==0&&route.Query==""&&route.Intent==4,"navigation cancels pending resume");

        bool full=true;
        void Save(){if(full)throw new IOException("synthetic full disk");}
        void Fails(Action change){
            try{change();throw new Exception("expected failure");}
            catch(IOException){}
        }
        int drafts=0;
        var editor=new ReviewViewModel(season,_=>drafts++,_=>Save());
        var edits=new SeasonEdits(_=>Save());
        editor.Edit("");
        check(!editor.Commit("")&&editor.HasDraft&&editor.Text==""&&season.Review=="原文"&&drafts==1,"save failure keeps blank draft");
        Fails(()=>edits.Favorite(season));
        Fails(()=>edits.Status(season,null));
        Fails(()=>edits.Rate(season,1));
        Fails(()=>edits.ToggleWatched(season,episode));
        Fails(()=>edits.Rewatch(season));
        check(!season.Favorite&&season.Manual&&season.Status=="看完"&&season.Rating==8&&season.Round==1,
            "failed library edits are rolled back");
        check(file.Position==42&&file.EndedNaturally&&episode.Watched&&file.Played.Single()==new Coverage(0,42),
            "failed rewatch restores time, completion and coverage");
        full=false;
        check(editor.Commit("定稿")&&!editor.HasDraft&&season.Review=="定稿","review retry");
        edits.Status(season,"搁置");
        edits.Rate(season,10);
        check(edits.Favorite(season)&&season.Status=="搁置"&&season.Manual&&season.Rating==10,"saved selection and rating");
        edits.Rewatch(season);
        check(!episode.Watched&&!file.EndedNaturally&&file.Position==0&&season.Round==2,"committed rewatch");
        string theme="跟随系统";
        var change=new PreferenceChange<string>(theme,x=>theme=x,Save);
        change.Apply("浅灰");
        full=true;
        Fails(()=>change.Apply("深灰"));
        check(theme=="浅灰","preference rollback uses latest successful selection");

        var state=new LibraryState();
        string video=Path.Combine(temporary,"ImportTest S01E01.mkv");
        File.WriteAllText(video,"sample");
        int saves=0;
        var session=new ImportSession(state,()=>saves++);
        var result=await session.Run([video],false,null,false);
        check(!session.Busy&&result is {FirstImport:true}&&saves==1,"import coordinator releases slot");
        try{await session.Run([video],false,season,false);throw new Exception("accepted detached destination");}
        catch(InvalidOperationException){check(!session.Busy&&saves==1,"stale import never saves");}
    }
}
