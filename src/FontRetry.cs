using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Windows.Threading;

namespace AnimeDesk;

internal sealed partial class LocalMiSans
{
    // A consent marker belongs to the current Windows user. Never put it in
    // the portable profile, SQLite, backups, or the WPF font scan directory.
    const string RetryVersion="YumeCream MiSans 4.009 "+AgreementHash;
    string RetryPath=>Path.Combine(Path.GetDirectoryName(folder)!,"MiSans.retry");
    internal (DateTimeOffset At,int Step)? ReadRetry()
    {
        try{
            if(!SafeRoot(false,true))return null;
            var file=new FileInfo(RetryPath);
            if(!file.Exists||file.Length>160||file.Attributes.HasFlag(FileAttributes.ReparsePoint))return null;
            var fields=File.ReadAllText(file.FullName).Split('|');
            if(fields.Length!=3||fields[0]!=RetryVersion||
                !long.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out long ticks)||
                !int.TryParse(fields[2],NumberStyles.None,CultureInfo.InvariantCulture,out int step)||step is <0 or >3)return null;
            return (DateTimeOffset.FromUnixTimeSeconds(ticks),step);
        }catch(Exception ex) when(Recoverable(ex)){return null;}
    }

    internal bool SetRetry(DateTimeOffset at,int step)
    {
        if(!SafeRoot(true,true)||Selected||PendingRemoval||Directory.Exists(folder))return false;
        var tmp=RetryPath+"."+Guid.NewGuid().ToString("N");
        try{
            using(var writer=new StreamWriter(new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
                writer.Write(FormattableString.Invariant($"{RetryVersion}|{at.ToUnixTimeSeconds()}|{step}"));
            // An unknown file or link is never treated as our consent record.
            File.Move(tmp,RetryPath,ReadRetry()!=null);
            return true;
        }finally{File.Delete(tmp);}
    }
    internal bool ForgetRetry()
    {
        try{
            if(ReadRetry()!=null)File.Delete(RetryPath);
            return ReadRetry()==null;
        }catch(Exception ex) when(Recoverable(ex)){return false;}
    }
    internal FileStream HoldDownload()
    {
        if(!SafeRoot(true,true))throw new IOException();
        // Portable copies and the installer may run in separate processes.
        string path=RetryPath+".lock";
        if(new FileInfo(path).LinkTarget!=null)throw new IOException();
        return new FileStream(path,FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
    }
}

internal enum FontAttempt { Skipped, Saved, Deferred, Failed }

// All decisions are made on the UI thread. Only the bounded transfer and
// verification run on a worker. A cold start does not reset an existing delay.
internal sealed class FontRetry(LocalMiSans fonts, Settings settings, Action? changed=null,
    Func<Settings,HttpClient>? connect=null, Func<DateTimeOffset>? clock=null, Func<bool>? available=null) : IDisposable
{
    readonly DispatcherTimer timer=new(DispatcherPriority.Background);
    CancellationTokenSource? running;
    bool disposed;
    DateTimeOffset Now=>clock?.Invoke()??DateTimeOffset.UtcNow;
    internal bool Pending=>!fonts.Selected&&!fonts.PendingRemoval&&fonts.ReadRetry()!=null;
    internal bool Busy=>running!=null;
    bool AutomaticPaused=>settings.Offline||settings.Private||
        settings.ProxyMode=="自定义"&&!ProxyOptions.ValidProxy(settings.ProxyEndpoint);

    internal void Pause()=>timer.Stop();

    internal void Refresh()
    {
        timer.Stop();
        timer.Tick-=Tick;
        if(disposed||Busy||AutomaticPaused||!Pending)return;
        // Check only local connectivity until it returns. No network probes.
        timer.Interval=TimeSpan.FromSeconds(30);
        timer.Tick+=Tick;
        timer.Start();
    }
    internal void ConnectionChanged()
    {
        running?.Cancel();
        Refresh();
    }
    internal bool Stop()
    {
        running?.Cancel();
        timer.Stop();
        return fonts.ForgetRetry();
    }
    public void Dispose()
    {
        disposed=true;
        running?.Cancel();
        timer.Stop();
        timer.Tick-=Tick;
    }
    async void Tick(object? sender,EventArgs args)
    {
        var outcome=await ResumeAsync();
        if(!disposed&&outcome!=FontAttempt.Skipped)changed?.Invoke();
    }
    internal async Task<FontAttempt> ResumeAsync()
    {
        if(disposed||Busy||AutomaticPaused){timer.Stop();return FontAttempt.Skipped;}
        if(fonts.Selected||fonts.PendingRemoval||fonts.ReadRetry() is not {} retry){timer.Stop();return FontAttempt.Skipped;}
        if(retry.At>Now||!Connected())return FontAttempt.Skipped;
        try{
            return await AcquireAsync(null,null,null,default,true);
        }catch(Exception ex) when(ex is OperationCanceledException or HttpRequestException||LocalMiSans.Recoverable(ex)){
            return ex is OperationCanceledException?FontAttempt.Skipped:FontAttempt.Failed;
        }
    }

    bool Connected()
    {
        try{return available?.Invoke()??NetworkInterface.GetIsNetworkAvailable();}
        catch(NetworkInformationException){return false;}
    }
    static bool Transient(Exception ex) => ex is OperationCanceledException or EndOfStreamException or HttpIOException or
        HttpRequestException { StatusCode:null or HttpStatusCode.RequestTimeout or >=HttpStatusCode.InternalServerError };
    bool Defer(int previous)
    {
        int minutes=previous switch{0=>30,1=>120,_=>720};
        return fonts.SetRetry(Now.AddMinutes(minutes),Math.Min(3,previous+1));
    }
    internal async Task<FontAttempt> AcquireAsync(string? archive,string? license,IProgress<int>? progress,
        CancellationToken cancel,bool automatic=false)
    {
        bool online=archive==null||license==null;
        if(disposed||Busy||fonts.Selected||fonts.PendingRemoval||online&&settings.Offline||automatic&&AutomaticPaused)
            return FontAttempt.Skipped;
        cancel.ThrowIfCancellationRequested();
        using var lease=fonts.HoldDownload();
        var prior=fonts.ReadRetry();
        if(automatic&&(prior==null||prior.Value.At>Now))return FontAttempt.Skipped;
        using var request=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        running=request;
        timer.Stop();
        try{
            if(automatic){
                // Reserve the retry before the first byte, including if another
                // instance starts or this process exits during a download.
                if(!Defer(prior!.Value.Step))return FontAttempt.Skipped;
            }else{
                if(!fonts.ForgetRetry())throw new IOException();
                if(archive==null&&!Connected())
                    return fonts.SetRetry(Now,0)?FontAttempt.Deferred:FontAttempt.Failed;
            }
            using var client=online?(connect??LocalMiSans.Connect)(settings):null;
            await Task.Run(()=>fonts.AcquireAsync(client,archive,license,progress,request.Token));
            fonts.ForgetRetry();
            return FontAttempt.Saved;
        }catch(Exception e) when(archive==null&&Transient(e)&&!request.IsCancellationRequested){
            if(automatic||Defer(0))return FontAttempt.Deferred;
            throw;
        }catch(Exception e) when(e is HttpRequestException||LocalMiSans.Recoverable(e)){
            // Never retry modified upstream content or an invalid connection.
            if(automatic&&!request.IsCancellationRequested)fonts.ForgetRetry();
            throw;
        }finally{
            running=null;
            Refresh();
        }
    }
}
