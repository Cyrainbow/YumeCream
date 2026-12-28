namespace AnimeDesk;

// SearchIndex owns its bounded key cache. Workers receive strings, never
// seasons or UI controls. Each profile cancels only the work it initiated.
internal sealed class SearchWarmup : IDisposable
{
    CancellationTokenSource? lifetime;
    bool stopped;

    internal Task Prepare(int total,IReadOnlyList<Season> added)
    {
        if(stopped||total<350||added.Count==0)return Task.CompletedTask;
        var token=(lifetime??=new()).Token;
        var titles=added.SelectMany(s=>s.Aliases.Append(s.Name).Append(s.Series))
            .Where(t=>!string.IsNullOrWhiteSpace(t)).Distinct().ToArray();
        return Task.Run(()=>{
            foreach(var title in titles){
                if(token.IsCancellationRequested)return;
                SearchIndex.Prepare(title);
            }
        });
    }

    public void Dispose()
    {
        stopped=true;
        lifetime?.Cancel();
        lifetime?.Dispose();
        lifetime=null;
    }
}
