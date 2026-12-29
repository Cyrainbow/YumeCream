using System.IO;
using System.Threading.Channels;
using System.Windows.Media.Imaging;

namespace AnimeDesk;

/// <summary>One private decoder, latest request wins. No network or persistent frame cache.</summary>
internal sealed class SeekPreview : IDisposable
{
    readonly Channel<int> _requests=Channel.CreateBounded<int>(new BoundedChannelOptions(1)
        {SingleReader=true, SingleWriter=true,FullMode=BoundedChannelFullMode.DropOldest});
    readonly CancellationTokenSource _cancel=new();
    readonly Task _worker;
    int _disposed;
    public SeekPreview(string path,Action<int,BitmapImage> ready)
    {
        _worker=Task.Run(()=>Loop(path,ready,_cancel.Token));
    }
    public void At(int second)=>_requests.Writer.TryWrite(second);
    async Task Loop(string path,Action<int,BitmapImage> ready,CancellationToken cancel)
    {
        var temp=Path.Combine(Path.GetTempPath(),"YumeCream-"+Guid.NewGuid()+".jpg");
        try
        {
            using var p=new MpvClient(0,true,true,true);
            bool WaitRestart()
            {
                var until=Environment.TickCount64+4500;
                while(!cancel.IsCancellationRequested && Environment.TickCount64<until)
                {
                    var m=p.Next(.04);
                    if(m.Id==MpvClient.Event.Restart) return true;
                    if(m.Id is MpvClient.Event.EndFile or MpvClient.Event.Shutdown)break;
                }
                return false;
            }
            p.Load(path);
            if(!WaitRestart()) return;
            await foreach(var second in _requests.Reader.ReadAllAsync(cancel))
            {
                await Task.Delay(115,cancel);
                if(_requests.Reader.TryPeek(out _))continue;
                if (p.Command("seek",second.ToString(),"absolute+keyframes")<0 || !WaitRestart())continue;
                if(cancel.IsCancellationRequested || _requests.Reader.TryPeek(out _))continue;
                if(p.Command("screenshot-to-file",temp,"video")>=0)
                {
                    var bitmap=FrameImage.Read(temp,240);
                    File.Delete(temp);
                    if(!cancel.IsCancellationRequested)ready(second,bitmap);
                }
            }
        }
        catch(Exception) { /* The time label remains available when the secondary decoder cannot read. */ }
        finally {try{File.Delete(temp);}catch(Exception){}}
    }
    internal Task DisposeAsync(){Dispose();return _worker;}
    public void Dispose()
    {
        if(Interlocked.Exchange(ref _disposed,1)!=0)return;
        _requests.Writer.TryComplete();
        _cancel.Cancel();
        _=_worker.ContinueWith(_=>_cancel.Dispose(),TaskScheduler.Default);
    }
}
