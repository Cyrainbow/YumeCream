using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using YumeCream.Mini;

namespace AnimeDesk;

// Only the shell starts and supervises the optional child. Each launch has
// fresh pipes; stale children cannot address a later session.
internal sealed class MiniSession : IDisposable
{
    const int JobObjectExtendedLimitInformation=9;
    const uint JobObjectLimitKillOnJobClose=0x2000;
    [StructLayout(LayoutKind.Sequential)]
    struct JobBasicLimitInfo
    {
        public long PerProcessUserTimeLimit,PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize,MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass,SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters
    {
        public ulong ReadOperationCount,WriteOperationCount,OtherOperationCount;
        public ulong ReadTransferCount,WriteTransferCount,OtherTransferCount;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct JobExtendedLimitInfo
    {
        public JobBasicLimitInfo BasicLimitInformation;
        public IoCounters IoInfo;
        public nuint ProcessMemoryLimit,JobMemoryLimit,PeakProcessMemoryUsed,PeakJobMemoryUsed;
    }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    static extern nint CreateJobObjectW(nint attributes,string? name);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    static extern bool SetInformationJobObject(nint job,int infoClass,in JobExtendedLimitInfo info,uint length);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]
    static extern bool AssignProcessToJobObject(nint job,nint process);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool CloseHandle(nint handle);

    nint job;
    readonly Process child;
    readonly StreamWriter input;
    readonly StreamReader output;
    readonly Task writing;
    Task<string?>? reading;
    Task pipesClosed=Task.CompletedTask;
    readonly Channel<string> outbound=Channel.CreateBounded<string>(32);
    readonly CancellationTokenSource lifetime=new();
    readonly TaskCompletionSource connected=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly MiniHideGuard concealment=new();
    internal string ReturnMode(MiniSettings options)=>concealment.ReturnMode(options);
    bool disposed;
#if VERIFY
    internal int Pid=>child.Id;
    internal bool PipesClosed=>disposed&&pipesClosed.IsCompletedSuccessfully;
    internal int? VerifiedExitCode {get;private set;}
    internal MiniEvent? Latest {get; private set;}
    internal int HiddenCount {get; private set;}
#endif
    static readonly UTF8Encoding Utf8=new(false,true);
    internal static string Executable=>Path.Combine(AppContext.BaseDirectory,"YumeCream.Mini.exe");

    internal MiniSession()
    {
        var info=new ProcessStartInfo(Executable,"--stdio-v1"){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=AppContext.BaseDirectory,
            RedirectStandardInput=true,StandardInputEncoding=Utf8,
            RedirectStandardOutput=true,StandardOutputEncoding=Utf8
        };
        child=Process.Start(info)??throw new IOException();
        try{
            AttachJob(child);
            input=child.StandardInput;
            output=child.StandardOutput;
            writing=Task.Run(Write);
        }catch{
            StopProcess();
            try{
                input?.Dispose();
                output?.Dispose();
            }finally{
                CloseProcess();
                lifetime.Dispose();
            }
            throw;
        }
    }
    void AttachJob(Process process)
    {
        // A restrictive parent job may prevent assignment. Keep stdio EOF as fallback.
        var h=CreateJobObjectW(0,null);
        if(h==0)return;
        try{
            JobExtendedLimitInfo info=new();
            info.BasicLimitInformation.LimitFlags=JobObjectLimitKillOnJobClose;
            if(SetInformationJobObject(h,JobObjectExtendedLimitInformation,in info,(uint)Marshal.SizeOf<JobExtendedLimitInfo>())&&
                AssignProcessToJobObject(h,process.Handle))job=h;
        }finally{if(job==0)CloseHandle(h);}
    }
    void CloseProcess()
    {
        try{child.Dispose();}
        finally{
            var h=Interlocked.Exchange(ref job,0);
            if(h!=0)CloseHandle(h);
        }
    }
    async Task Write()
    {
        try{
            await connected.Task.WaitAsync(lifetime.Token);
            await foreach(var line in outbound.Reader.ReadAllAsync(lifetime.Token))
                await input.WriteLineAsync(line);
        }catch(Exception){StopProcess();}
        finally{try{input.Dispose();}catch(IOException){/* Child already exited. */}}
    }
    void StopProcess()
    {
        try{if(!child.HasExited)child.Kill();}catch{}
    }
    internal void Send(MiniCommand message)
    {
        if(disposed)return;
        if(message.Kind=="hide"){
            message=message with{HideRequest=concealment.Begin()};
            _=CheckConcealed(message.HideRequest);
        }else if(message.Kind=="show")concealment.Cancel();
        var data=JsonSerializer.Serialize(message);
        if(data.Length>524288||!outbound.Writer.TryWrite(data))StopProcess();
    }
    async Task CheckConcealed(long request)
    {
        // Never leave the video on screen indefinitely if the renderer has stopped responding.
        try{
            var token=lifetime.Token;
            await connected.Task.WaitAsync(token);
            await Task.Delay(850,token);
            if(!disposed&&request==concealment.Pending)StopProcess();
        }catch(OperationCanceledException){/* Session closed. */}
    }
    internal async Task<string> ListenAsync(Action<MiniEvent> receive)
    {
        string result="error";
        try{
            bool confirmed=false;
            while(!disposed){
                reading=output.ReadLineAsync(lifetime.Token).AsTask();
                var line=await reading.WaitAsync(TimeSpan.FromSeconds(confirmed?45:15),lifetime.Token);
                reading=null;
                if(disposed||line==null)break;
                if(line.Length>65536)throw new InvalidDataException();
                var msg=JsonSerializer.Deserialize<MiniEvent>(line)??throw new InvalidDataException();
                if(!confirmed&&msg.Kind!="ready")throw new InvalidDataException();
                if(!confirmed){confirmed=true;connected.TrySetResult();}
                if(msg.Kind=="hidden"&&concealment.Acknowledge(msg.HideRequest)){
#if VERIFY
                    HiddenCount++;
#endif
                }
#if VERIFY
                Latest=msg;
#endif
                receive(msg);
                if(msg.Kind is "return" or "exit" or "detail" or "tray" or "error" or "shutdown"){
                    result=msg.Kind;
                    break;
                }
            }
            await child.WaitForExitAsync(lifetime.Token).WaitAsync(TimeSpan.FromSeconds(4));
#if VERIFY
            VerifiedExitCode=child.ExitCode;
#endif
            if(child.ExitCode!=0)result="error";
        }catch(Exception){StopProcess();result="error";}
        finally{Dispose();}
        return result;
    }
    public void Dispose()
    {
        if(disposed)return;
        bool ready=connected.Task.IsCompleted;
        if(ready)Send(new("shutdown"));
        disposed=true;
        outbound.Writer.TryComplete();
        try{
            if(!ready||!child.WaitForExit(1200))StopProcess();
        }
        catch(InvalidOperationException){StopProcess();}
        finally{
            lifetime.Cancel();
            // Redirected synchronous streams belong to their reader/writer.
            // A timeout may still have a read in flight. Do not race that read
            // or wait on the dispatcher to release the pipe.
            pipesClosed=ClosePipesAsync(reading);
            CloseProcess();
        }
    }
    async Task ClosePipesAsync(Task<string?>? pending)
    {
        try{
            if(pending!=null)await pending.ConfigureAwait(false);
        }catch(Exception){/* A cancelled or broken pipe is expected during shutdown. */}
        finally{
            try{output.Dispose();}
            finally{
                try{await writing.ConfigureAwait(false);}
                finally{lifetime.Dispose();}
            }
        }
    }
}
