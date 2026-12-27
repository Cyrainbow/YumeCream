using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using AnimeDesk;

static void Check(bool condition,string label)
{
    if(!condition)throw new InvalidOperationException(label);
    Console.WriteLine("PASS "+label);
}

static async Task Rejected(string reason)
{
    var result=await LocalPlayerCore.LoadAsync();
    Check(!result.Loaded&&!LocalPlayerCore.IsLoaded&&result.Error.Contains(reason),"reject "+reason);
    try{
        using var unexpected=new MpvClient(0,silent:true,preview:true);
        throw new Exception("Unverified P/Invoke was allowed");
    }catch(DllNotFoundException e)when(e.Message.Contains("播放器文件")){
        Check(true,"no native fallback to current directory or PATH");
    }
}

if(args is ["--reject",var reason]){
    await Rejected(reason);
    return;
}
var assembly=Assembly.GetExecutingAssembly();
using var manifest=assembly.GetManifestResourceStream(LocalPlayerCore.Manifest);
Check(!LocalPlayerCore.IsLoaded,"startup is lazy");
if(manifest==null){
    await Rejected("不完整");
    Console.WriteLine("Native build absent. Playback checks require NativeCoreDir.");
    return;
}
using var package=JsonDocument.Parse(manifest);
var files=package.RootElement.GetProperty("files").EnumerateObject().Select(p=>p.Name).ToArray();
Check(files.Contains("libmpv-2.dll")&&files.Any(n=>n.StartsWith("avcodec-"))&&files.Any(n=>n.StartsWith("libass-")),
    "bundled mpv + FFmpeg + libass");
var app=AppContext.BaseDirectory;
var scratch=Directory.CreateTempSubdirectory("YumeCream-CoreChecks-");
try{
    // Damage only the disposable copy. Keep the real complete build available
    // on the child process's ordinary search path to expose accidental fallback.
    string Copy(string name){
        var target=Path.Combine(scratch.FullName,name);
        File.Copy(Path.Combine(app,name),target);
        return target;
    }
    var host=Path.GetFileNameWithoutExtension(assembly.Location);
    foreach(var suffix in new[]{".dll",".deps.json",".runtimeconfig.json"})Copy(host+suffix);
    var executable=Copy(host+".exe");
    async Task Child(string message){
        var start=new ProcessStartInfo(executable){UseShellExecute=false,WorkingDirectory=app,CreateNoWindow=true};
        start.ArgumentList.Add("--reject");
        start.ArgumentList.Add(message);
        start.Environment["PATH"]=app+Path.PathSeparator+start.Environment["PATH"];
        using var process=Process.Start(start)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Check(process.ExitCode==0,"isolated rejection of "+message);
    }
    await Child("不完整");
    var codec=files.Single(n=>n.StartsWith("avcodec-"));
    foreach(var name in files.Where(n=>n!=codec))Copy(name);
    await Child("不完整");
    using(var file=File.Open(Copy(codec),FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
        int first=file.ReadByte();
        file.Position=0;
        file.WriteByte((byte)(first^1));
    }
    await Child("校验失败");
}
finally{scratch.Delete(true);}

var clock=Stopwatch.StartNew();
var loads=Enumerable.Range(0,8).Select(_=>LocalPlayerCore.LoadAsync()).ToArray();
var results=await Task.WhenAll(loads);
Check(results.All(x=>x.Loaded)&&LocalPlayerCore.IsLoaded&&LocalPlayerCore.LoadAsync().IsCompletedSuccessfully,
    $"concurrent verified load and immediate reuse ({clock.ElapsedMilliseconds} ms)");
using(var preview=new MpvClient(0,silent:true,preview:true)){
    Check(preview.Get("mpv-version").Length>0&&preview.Get("ffmpeg-version").Length>0,"mpv and FFmpeg native API");
    if(args is [var sample]){
        var entry=preview.Load(Path.GetFullPath(sample));
        clock.Restart();
        while(clock.ElapsedMilliseconds<10000){
            var ev=preview.Next(.05);
            if(ev.Id==MpvClient.Event.Restart)break;
            if(ev.Id==MpvClient.Event.EndFile)throw new Exception("early end of file");
        }
        Check(clock.ElapsedMilliseconds<10000&&entry>0&&preview.Number("duration")>0,"decode sample in silent preview mode");
    }
}
using(var player=new MpvClient(0,silent:true))
    Check(player.Get("gpu-api")=="d3d11"&&player.Get("vo")=="gpu-next","production player options");
