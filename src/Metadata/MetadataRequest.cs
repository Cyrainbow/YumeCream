namespace AnimeDesk;

// One instance per surface, on the same owner context as MetadataJobs. Cancelling
// the surface cannot discard another caller's queue or reset its HTTP client.
internal sealed class MetadataRequest(MetadataJobs jobs) : IDisposable
{
    CancellationTokenSource? current;
    bool disposed;

    internal bool Active=>current is {IsCancellationRequested:false}&&jobs.Owns(current.Token);

    internal async Task RunAsync(Func<CancellationToken,Task<string>> work,Action<string>? message=null)
    {
        if(disposed||current!=null)return;
        using var request=new CancellationTokenSource();
        current=request;
        try{await jobs.RunAsync(work,message:message,owner:request.Token);}
        finally{current=null;}
    }

    internal void Cancel()=>current?.Cancel();

    public void Dispose()
    {
        disposed=true;
        Cancel();
    }
}
