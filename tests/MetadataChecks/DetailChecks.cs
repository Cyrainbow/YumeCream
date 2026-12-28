using AnimeDesk;
using System.IO;
using System.Text.Json;

internal static class DetailChecks
{
    internal static async Task Run(string root,Action<bool,string> check)
    {
        var sequel=new BgmLink(23,"sequel","续集",true);
        var actor=new BgmActor("actor","","","","https://lain.bgm.tv/pic/crt/l/test.jpg");
        var data=new BangumiSnapshot{Id=21,Name="online",Related=[sequel],Cast=[actor]};
        var season=new Season{BangumiId=21,Name="local",Metadata=data,Locked=[nameof(Season.Name),nameof(Season.Summary)]};
        var library=new LibraryState{Seasons=[season]};
        bool full=true;
        string saved="";
        void Save()
        {
            if(full)throw new IOException("disk");
            saved=JsonSerializer.Serialize(library);
        }
        var writer=new MetadataWriter(library,root,Save);
        var choices=new FieldSelection(season,root);
        choices.Toggle(nameof(Season.Summary));
        check(choices.Count==0,"missing cached values cannot remove a manual lock");
        choices.Toggle(nameof(Season.Name));
        try{choices.Apply(writer);throw new Exception("expected write failure");}catch(IOException){}
        full=false;
        season.Rating=8;
        Save();
        Season Reload()=>JsonSerializer.Deserialize<LibraryState>(saved)!.Seasons.Single();
        var old=Reload();
        check(old.Name=="local"&&old.Locked.Count==2&&old.Rating==8,"failed restore stays rolled back across unrelated save and reload");
        choices.Apply(writer);
        var restored=Reload();
        check(restored.Name=="online"&&restored.Locked.SetEquals([nameof(Season.Summary)])&&restored.Rating==8,
            "retry restores only selected cached fields, without losing other edits");

        using var api=new BangumiClient(root,library.Prefs,()=>throw new Exception("no network"));
        using var jobs=new MetadataJobs(library,root,api,new(api,root),writer,()=>{},_=>{});
        var picture=new TaskCompletionSource<string>();
        var related=new TaskCompletionSource<BangumiSnapshot>();
        int updated=0;
        var page=new SeasonInfoSession(library,season,jobs,(_,_)=>picture.Task,(_,_)=>related.Task);
        var loading=page.PortraitsAsync(_=>updated++);
        page.Cancel();
        picture.SetResult("late");
        await loading;
        check(updated==0&&!jobs.Busy,"leaving cast view rejects a late portrait");
        loading=page.RelatedAsync(sequel,_=>updated++);
        var preview=MetadataTarget.Capture(season);
        season.BangumiId=32;
        related.SetResult(new(){Id=23});
        await loading;
        check(updated==0,"rebound season cannot open an old related subject");
        var pause=DateTimeOffset.UtcNow.AddMinutes(30);
        library.Prefs.ImportPauseUntil=pause;
        await jobs.ConfirmedBatchAsync([preview],true);
        check(library.Prefs.ImportPauseUntil==pause,"rejecting stale confirmation preserves cooldown without an HTTP attempt");
        check(jobs.Activity.Contains("重新核对")&&jobs.Runner.Version==0,"batch preview must still describe the same association on confirm");
    }
}
