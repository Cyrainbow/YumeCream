namespace AnimeDesk;

// Only the synchronous reconciliation step owns the journal. Never hold it
// across a scan, an await or a UI prompt. Undo targets the original objects
// and only the fields and memberships this operation actually changed.
internal sealed class MediaChanges
{
    readonly Stack<Action> undo=[];
    internal bool Changed=>undo.Count!=0;
    HashSet<string>? indexed;
    Dictionary<string,List<string>>? aliases;

    void Rollback()
    {
        while(undo.TryPop(out var restore))restore();
    }

    // Only return immutable values. Restore the live owners before showing a
    // modal dialog or awaiting a backup, even when validation throws.
    internal static T Preview<T>(Func<MediaChanges,T> project)
    {
        var changes=new MediaChanges();
        try{return project(changes);}
        finally{changes.Rollback();}
    }

    internal static T Run<T>(Func<MediaChanges,T> edit,Action? save=null)
    {
        var changes=new MediaChanges();
        try{
            var result=edit(changes);
            save?.Invoke();
            return result;
        }catch{
            changes.Rollback();
            throw;
        }
    }

    internal static void Run(Action<MediaChanges> edit,Action? save=null)=>
        Run(changes=>{edit(changes);return true;},save);

    internal void Set<T>(T previous,T next,Action<T> assign)
    {
        if(EqualityComparer<T>.Default.Equals(previous,next))return;
        undo.Push(()=>assign(previous));
        assign(next);
    }

    internal void Add<T>(List<T> list,T value)
    {
        int index=list.Count;
        list.Add(value);
        undo.Push(()=>list.RemoveAt(index));
    }

    internal bool Remove<T>(List<T> list,T value)
    {
        int index=list.IndexOf(value);
        if(index<0)return false;
        var original=list[index];
        list.RemoveAt(index);
        undo.Push(()=>list.Insert(index,original));
        return true;
    }

    // Preserve order and list identity. Only remember removed references.
    // A failed clear can restore all rows in one pass even on a large library.
    internal void RemoveWhere<T>(List<T> list,Predicate<T> predicate)
    {
        var removed=new List<(int Index,T Value)>();
        for(int i=0;i<list.Count;i++)
            if(predicate(list[i]))removed.Add((i,list[i]));
        if(removed.Count==0)return;
        list.RemoveAll(predicate);
        undo.Push(()=>{
            int last=list.Count-1;
            int next=removed.Count-1;
            foreach(var row in removed)list.Add(row.Value);
            for(int i=list.Count-1;i>=0;i--)
                list[i]=next>=0&&removed[next].Index==i?removed[next--].Value:list[last--];
        });
    }

    // A legacy set may contain multiple spellings of the same path. Index
    // once per journal and keep each original string for an exact rollback.
    Dictionary<string,List<string>> Aliases(HashSet<string> paths)
    {
        if(indexed==paths)return aliases!;
        indexed=paths;
        aliases=paths.GroupBy(p=>p,FolderBindings.Comparer)
            .ToDictionary(g=>g.Key,g=>g.ToList(),FolderBindings.Comparer);
        return aliases;
    }

    internal void Ignore(HashSet<string> paths,string path)
    {
        if(Aliases(paths).TryAdd(path,[path])&&paths.Add(path))undo.Push(()=>paths.Remove(path));
    }

    internal void RestorePath(HashSet<string> paths,string path)
    {
        if(!Aliases(paths).Remove(path,out var originals))return;
        foreach(var original in originals)
            if(paths.Remove(original))undo.Push(()=>paths.Add(original));
    }
}
