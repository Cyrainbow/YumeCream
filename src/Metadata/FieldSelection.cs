using System.IO;

namespace AnimeDesk;

// A local draft. Only MetadataWriter may release the chosen locks or save.
internal sealed class FieldSelection
{
    internal sealed record Option(string Key,string Title,string Caption,string Photo);
    readonly MetadataTarget target;
    readonly BangumiSnapshot original;
    readonly HashSet<string> selected=[];
    internal IReadOnlyList<Option> Items {get;}
    internal int Count=>selected.Count;
    internal bool Selected(string key)=>selected.Contains(key);

    internal FieldSelection(Season s,string root)
    {
        target=MetadataTarget.Capture(s);
        original=s.Metadata;
        var m=original;
        var options=new List<Option>();
        void Add(string key,string title,string caption,string photo="")
        {
            if(s.Locked.Contains(key))options.Add(new(key,title,caption,photo));
        }
        Add(nameof(s.Name),"显示名称",m.Name);
        Add(nameof(s.Year),"年份",m.Year>0?m.Year.ToString():"");
        Add(nameof(s.Total),"正片总集数",m.Total>0?m.Total.ToString():"");
        Add(nameof(s.Finished),"完结状态",m.End==""?"":m.Finished?"已完结":"尚未结束");
        Add(nameof(s.Summary),"简介",m.Summary);
        Add(nameof(s.Aliases),"别名",string.Join("、",m.Aliases));
        Add(nameof(s.Genres),"类型",string.Join("、",m.Genres));
        Add(nameof(s.Cover),"封面",File.Exists(Path.Combine(root,m.CachedImage))?"恢复上次缓存的封面":"",m.CachedImage);
        Add(nameof(s.Background),"详情背景","清除指定图片，恢复默认背景。原始文件会保留。");
        Items=options;
    }

    internal void Toggle(string key)
    {
        if(!selected.Remove(key)&&Items.Any(x=>x.Key==key&&x.Caption!=""))selected.Add(key);
    }

    internal void Apply(MetadataWriter writer)
    {
        if(selected.Count==0||target!=MetadataTarget.Capture(target.Season)||!target.Season.Locked.IsSupersetOf(selected))
            throw new InvalidOperationException("资料已变化。");
        writer.RestoreFields(target.Season,original,selected);
    }
}
