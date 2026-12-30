using AnimeDesk;

internal static class FolderMonitorChecks
{
    internal static async Task Run(string tmp,Action<bool,string> check)
    {
        foreach(bool parent in new[]{true,false})await ReplacedWithVideo(tmp,parent,check);
    }

    static async Task ReplacedWithVideo(string tmp,bool parent,Action<bool,string> check)
    {
        string folder=Path.Combine(tmp,"root-video-"+parent),path=Path.Combine(folder,"Harbor S01E01.mkv");
        Directory.CreateDirectory(path);
        using var store=new Store(Path.Combine(tmp,"root-db-"+parent));
        var state=store.Load();
        void Save()=>store.Save(state);
        await new ImportSession(state,Save).Run(parent?[folder,path]:[path],false,null,false);
        Directory.Move(path,path+".old");
        File.WriteAllText(path,"replacement");
        await new ImportSession(state,Save).Run([path],false,null,false);
        var episode=state.Seasons.Single().Episodes.Single();
        var file=episode.Files.Single();
        Watch.Update(state,state.Seasons.Single(),episode,file,new(),0,5,90,5);
        new MediaEdits(state,Save).Detach(file);
        foreach(bool rescan in new[]{false,true}){
            state=store.Load();
            await new ImportSession(state,Save).Run(rescan?[]:state.Roots.ToArray(),!rescan,null,rescan);
            var saved=store.Load();
            var ep=saved.Seasons.Single().Episodes.Single();
            check(ep.Files.Count==0&&ep.DetachedVersions is [{File:var retained}]&&retained.Id==file.Id&&
                retained.Position==5&&saved.History.Single().FileId==file.Id&&saved.IgnoredPaths.Contains(path),
                $"a saved root cannot reattach its replacement video, parent={parent}, rescan={rescan}");
        }
        await new ImportSession(state,Save).Run([path],false,null,false);
        var restored=store.Load();
        check(restored.Seasons.Single().Episodes.Single().Files.Single().Id==file.Id&&
            restored.IgnoredPaths.Count==0,"picking the file explicitly can still restore the original cut");
    }
}
