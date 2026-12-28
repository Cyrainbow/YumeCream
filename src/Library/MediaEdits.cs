namespace AnimeDesk;

// Manual file operations have one commit, including all related rows and
// directory rules. The shell retains the prompt and pre-operation backup.
internal sealed class MediaEdits(LibraryState state,Action save)
{
    internal void SetDefault(Episode episode,MediaFile file)
    {
        if(!episode.Files.Contains(file)||string.IsNullOrWhiteSpace(file.Id)||episode.Files.Count(f=>f.Id==file.Id)!=1||
            !state.Seasons.Any(s=>s.Episodes.Contains(episode)))
            throw new InvalidOperationException("文件归属已变化，请重新选择。");
        MediaPathClaims.RequireAvailable(state,[file.Path]);
        MediaChanges.Run(c=>c.Set(episode.PreferredFileId,file.Id,id=>episode.PreferredFileId=id),save);
    }

    internal void Detach(MediaFile file)=>
        MediaChanges.Run(c=>LibraryScanner.Detach(state,file,c),save);

    internal Task<int> VerifyRetainedAsync(string path,Func<bool>? isClosing=null)=>
        LibraryScanner.VerifyRetainedAsync(state,path,save,isClosing);

    internal Season Reassign(CorrectionPlan preview)
    {
        preview.Verify(state);
        var edit=preview.Input;
        return Reassign(edit.Source,edit.Selected,preview.Moves.Select(m=>(m.File,m.Number)),
            edit.Series,edit.SeasonNumber,edit.Kind,edit.RememberFolder,preview.Target);
    }

    internal Season Reassign(Season source,MediaFile selected,IEnumerable<(MediaFile file,double number)> plan,
        string series,int seasonNumber,string kind,bool rememberFolder,Season? target=null)
    {
        var items=plan.ToArray();
        var files=items.Select(item=>item.file).ToHashSet();
        var current=source.Episodes.SingleOrDefault(e=>e.Files.Contains(selected));
        if(!state.Seasons.Contains(source)||current==null||!files.Contains(selected)||files.Count!=items.Length)
            throw new InvalidOperationException("文件归属已变化，请重新确认。");
        var folder=System.IO.Path.GetDirectoryName(selected.Path)??"";
        var eligible=source.Episodes.Where(e=>e.Kind==current.Kind).SelectMany(e=>e.Files)
            .Where(f=>files.Contains(f)&&(f==selected||!f.Pending&&
                LibraryScanner.SameFolder(folder,System.IO.Path.GetDirectoryName(f.Path)??"")));
        if(!files.SetEquals(eligible))
            throw new InvalidOperationException("批量调整仅限本季同一目录的同类视频，其他视频请单独确认。");
        MediaPathClaims.RequireAvailable(state,files.Select(f=>f.Path));
        return MediaChanges.Run(c=>{
            var dest=LibraryScanner.Destination(state,series,seasonNumber,c,target);
            if(rememberFolder)LibraryScanner.Remember(state,selected,source,dest,items.Single(x=>x.file==selected).number,kind,c);
            EpisodeAssignment.Apply(state,dest,items.Select(x=>new EpisodeAssignment.Request(x.file,x.number,kind)),c);
            LibraryImport.RemoveEmpty(state,source,dest,c);
            return dest;
        },save);
    }

    internal void MoveRoot(string oldRoot,string newRoot)
    {
        if(!state.Roots.Any(r=>LibraryScanner.SameFolder(r,oldRoot)))
            throw new InvalidOperationException("原文件夹已变更。");
        MediaChanges.Run(c=>LibraryScanner.MoveRoot(state,oldRoot,newRoot,c),save);
    }

    internal void RemoveRoot(string root)=>
        MediaChanges.Run(c=>c.Remove(state.Roots,root),save);

    internal void Unbind(string folder)=>
        MediaChanges.Run(c=>LibraryScanner.Unbind(state,folder,c),save);

    internal Task<int> RefreshAsync(Func<bool>? isClosing=null)=>
        LibraryScanner.RefreshAndSaveAsync(state,save,isClosing);
}
