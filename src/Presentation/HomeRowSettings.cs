namespace AnimeDesk;

internal sealed class HomeRowSettings(Settings prefs,Action<List<string>> commit)
{
    internal IEnumerable<string> Options=>prefs.HomeRows.Concat(["继续观看","最近添加","正在追番","我的收藏"]).Distinct();

    internal void Move(string name,int delta)
    {
        var rows=prefs.HomeRows.ToList();
        int i=rows.IndexOf(name),j=i+delta;
        if(i<0||j<0||j>=rows.Count||i==j)return;
        rows.RemoveAt(i);
        rows.Insert(j,name);
        commit(rows);
    }

    internal void Toggle(string name,bool show)
    {
        var rows=prefs.HomeRows.ToList();
        if(rows.Contains(name)==show)return;
        if(show)rows.Add(name);else rows.Remove(name);
        commit(rows);
    }
}
