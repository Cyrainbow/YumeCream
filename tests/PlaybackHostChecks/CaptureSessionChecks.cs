using AnimeDesk;

// Real temporary file operations. The frame source and clipboard are test
// doubles; the WPF harness checks the actual encoded pixels separately.
internal static class CaptureSessionChecks
{
    static readonly PlayerItem Item=new("one","fixture.mkv","Series","Episode 1");

    internal static async Task Run(Action<bool,string> check)
    {
        var root=Directory.CreateTempSubdirectory("CaptureSession-");
        try{
            await Requests(root.FullName,check);
            await DelayedEncoding(root.FullName,check);
            await Publishing(root.FullName,check);
            await RetryAndPreview(root.FullName,check);
        }finally{root.Delete(true);}
    }

    static async Task Requests(string root,Action<bool,string> check)
    {
        int writes=0,copies=0,registrations=0,prompts=0;
        string copied="",content="",notice="";
        bool allow=false,askedCopy=false;
        var session=new CaptureSession(root,true,_=>registrations++,message=>notice=message);
        CaptureMode? requested=null;
        using var life=new CancellationTokenSource();
        CaptureSource source=new(Item,life.Token,()=>true,(mode,path,_)=>{
            writes++;
            requested=mode;
            File.WriteAllText(path,"clean");
            return Task.FromResult((4d,true,false));
        });
        bool Confirm(bool copy){prompts++;askedCopy=copy;return allow;}
        void Copy(string path){copies++;copied=path;content=File.ReadAllText(path);}
        Task<IReadOnlyList<PlayerCapture>> Take(CaptureSource current,bool clipboard=false)=>
            session.TakeAsync(current,CaptureMode.Both,clipboard,Confirm,Copy);

        await Take(source);
        check(prompts==1&&!askedCopy&&writes==0&&!Directory.EnumerateFileSystemEntries(root).Any(),"private save declined before IO");
        await Take(source,true);
        check(prompts==2&&askedCopy&&copies==0&&writes==0,"private clipboard cancelled");
        allow=true;
        var shots=await Take(source,true);
        check(content=="clean"&&notice=="已复制画面","clipboard sees staged frame");
        check(requested==CaptureMode.Clean&&copies==1&&shots.Count==0&&registrations==0&&!File.Exists(copied),
            "clipboard uses one clean frame, no archive and no temporary file");
        await session.TakeAsync(source,CaptureMode.Subtitles,true,Confirm,Copy);
        check(copies==2&&content=="clean","subtitle fallback copies staged frame");
        check(requested==CaptureMode.Subtitles&&notice.Contains("原画")&&!File.Exists(copied),"clipboard subtitle fallback");
        await session.TakeAsync(source,CaptureMode.Clean,true,Confirm,path=>{copied=path;throw new IOException();});
        check(!File.Exists(copied)&&notice.Contains("未能复制")&&registrations==0,"clipboard busy cleans staging");
        shots=await Take(source);
        check(shots is [{Subtitles:false,Position:4}]&&registrations==1&&notice.Contains("没有可用字幕"),"subtitle gap saves only one clean image");

        var waiting=source with {Ready=()=>false};
        int before=writes;
        var first=Take(waiting);
        check((await Take(source)).Count==0&&writes==before,"second trigger ignored during seek");
        session.Cancel();
        using var other=new CancellationTokenSource();
        var second=Take(waiting with {Lifetime=other.Token});
        check((await first).Count==0&&(await Take(source)).Count==0&&writes==before,"old continuation cannot unlock another request");
        other.Cancel();
        check((await second).Count==0&&writes==before,"retired source never decoded");
        await Take(waiting);
        check(writes==before&&notice.Contains("定位"),"timeout has no file side effects");
        var reload=source with {Item=Item with {Id="two",EpisodeLabel="Episode 2"}};
        check((await Take(reload)) is [{Item.Id:"two"}]&&writes==before+1,"next source remains usable");
        await session.TakeAsync(source,CaptureMode.Clean,false,_=>{life.Cancel();return true;},Copy);
        check(writes==before+1&&registrations==2,"episode changed inside modal confirmation");
        var stale=source with {Lifetime=default,Write=(_,path,_)=>{
            copied=path;
            File.WriteAllText(path,"old");
            session.Cancel();
            return Task.FromResult((3d,true,false));
        }};
        check((await Take(stale)).Count==0&&!File.Exists(copied)&&registrations==2,"cancelled write discarded before publish");
    }

    static async Task DelayedEncoding(string root,Action<bool,string> check)
    {
        int registrations=0,writes=0,copies=0,notices=0;
        var session=new CaptureSession(root,false,_=>registrations++,_=>notices++);
        foreach(bool clipboard in new[]{false,true}){
            using var lifetime=new CancellationTokenSource();
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string pending="";
            var before=writes;
            CaptureSource source=new(Item,lifetime.Token,()=>true,async (_,plain,_)=>{
                writes++;
                pending=plain;
                File.WriteAllText(plain,"encoding");
                await done.Task;
                return (4,true,false);
            });
            Task<IReadOnlyList<PlayerCapture>> Take()=>session.TakeAsync(
                source,CaptureMode.Clean,clipboard,_=>true,_=>copies++);
            var first=Take();
            check(!first.IsCompleted&&File.Exists(pending)&&writes==before+1,"encoder returns control before publication");
            check((await Take()).Count==0&&writes==before+1,"no second encode while native writer is active");
            if(clipboard)session.Cancel();else lifetime.Cancel();
            check(File.Exists(pending),"staging path belongs to encoder until completion");
            done.SetResult();
            check((await first).Count==0&&!File.Exists(pending)&&registrations==0&&copies==0&&notices==0,
                "retired encoder cleans staging without a late registration, copy or toast");
        }
        var next=await session.TakeAsync(new(Item,default,()=>true,Pair),CaptureMode.Both,false,_=>true,_=>{});
        check(next.Count==2&&registrations==2,"a fresh request can publish after cancellation");
    }

    static Task<(double,bool,bool)> Pair(CaptureMode mode,string plain,string captioned)
    {
        File.WriteAllText(plain,"clean");
        File.WriteAllText(captioned,"subs");
        return Task.FromResult((7d,true,true));
    }

    static async Task Publishing(string root,Action<bool,string> check)
    {
        string folder=Path.Combine(root,"publish");
        var stamp=new DateTime(2026,1,1);
        Task<CaptureBatch> Publish()=>CaptureFiles.WriteAsync(Item,folder,CaptureMode.Both,Pair,null,default,stamp);
        var batch=await Publish();
        check(batch.Saved is [{Subtitles:false,Position:7},{Subtitles:true,Position:7}]&&!batch.Incomplete,"pair published with common origin");
        check(batch.Saved[0].GroupId!=""&&batch.Saved[0].GroupId==batch.Saved[1].GroupId,
            "only a completed pair is assigned one frame token");
        var clean=batch.Saved[0].Path;
        var captioned=batch.Saved[1].Path;
        File.WriteAllText(clean,"original");
        try {await Publish();check(false,"expected name conflict");}
        catch(IOException){}
        check(File.ReadAllText(clean)=="original"&&Directory.GetFiles(folder).Length==2,"first collision never overwrites or leaks staging files");
        File.Delete(clean);
        File.WriteAllText(captioned,"existing");
        var partial=await Publish();
        check(partial.Saved.Single().GroupId=="","partial publication does not claim a pair");
        check(partial.Incomplete&&partial.Saved is [{Subtitles:false}]&&File.ReadAllText(clean)=="clean"
            &&File.ReadAllText(captioned)=="existing"&&Directory.GetFiles(folder).Length==2,"second collision retains both the user's original and the new clean image");
        check(Path.GetFileName(CaptureFiles.Folder(root,Item with {Title="CON"}))=="_CON"
            &&Path.GetFileName(CaptureFiles.Folder(root,Item with {Title=".."}))=="未命名","folder stays under configured root");
        check(CaptureFiles.Folder("",Item)==""&&CaptureFiles.Folder("relative",Item)=="","offline storage does not select the working directory");
        int calls=0;
        var unavailable=new CaptureSession("",false,_=>calls++,_=>{});
        var refused=await unavailable.TakeAsync(new(Item,default,()=>true,(mode,plain,captioned)=>{
            calls++;
            return Pair(mode,plain,captioned);
        }),CaptureMode.Both,false,_=>true,_=>{});
        check(calls==0&&refused.Count==0,"unavailable root fails before requesting or publishing a frame");

        var registered=new List<PlayerCapture>();
        string notice="";
        var session=new CaptureSession(root,false,registered.Add,text=>notice=text);
        Task<IReadOnlyList<PlayerCapture>> Save(CaptureWriter write)=>session.TakeAsync(
            new(Item,default,()=>true,write),CaptureMode.Both,false,_=>throw new InvalidOperationException(),_=>throw new InvalidOperationException());
        var failed=await Save((_,path,_)=>{
            File.WriteAllText(path,"truncated");
            throw new UnauthorizedAccessException();
        });
        check(failed.Count==0&&registered.Count==0&&notice.Contains("未能保存"),"permission failure never registers an incomplete file");
        var result=await Save((_,plain,subs)=>{
            File.WriteAllText(plain,"completed");
            File.WriteAllText(subs,"truncated");
            throw new CaptionWriteFailed(9,new IOException());
        });
        check(result is [{Subtitles:false,Position:9}]&&registered.SequenceEqual(result)
            &&File.ReadAllText(result[0].Path)=="completed"&&notice.Contains("字幕版未能写入"),"encoding failure publishes and registers only the verified original");
        bool offline=true;
        var interrupted=new CaptureSession(root,false,shot=>{
            if(offline)throw new IOException();
            registered.Add(shot);
        },text=>notice=text);
        var retry=await interrupted.TakeAsync(new(Item with {EpisodeLabel="Interrupted pair"},default,()=>true,(_,plain,_)=>{
            File.WriteAllText(plain,"completed");
            throw new CaptionWriteFailed(12,new IOException());
        }),CaptureMode.Both,false,_=>true,_=>{});
        check(retry is [{Subtitles:false}]&&interrupted.PendingCount==1&&notice.Contains("字幕版")&&notice.Contains("重试"),
            "the missing caption and failed registration are both visible");
        offline=false;
        interrupted.Retry();
        interrupted.Retry();
        check(interrupted.PendingCount==0&&registered.Count==2&&registered.Last()==retry[0],"retry registers the surviving original only once");
        check(!Directory.EnumerateFiles(root,".capture-*",SearchOption.AllDirectories).Any(),"staging files cleaned after failure");
    }

    static async Task RetryAndPreview(string root,Action<bool,string> check)
    {
        var calls=new List<PlayerCapture>();
        bool fail=true;
        var session=new CaptureSession(root,false,shot=>{
            calls.Add(shot);
            if(fail&&shot.Subtitles)throw new IOException();
        },_=>{});
        var pair=await session.TakeAsync(new(Item,default,()=>true,Pair),CaptureMode.Both,false,_=>true,_=>{});
        check(pair.Count==2&&session.PendingCount==1&&pair.All(s=>File.Exists(s.Path)),"registration failure preserves both files");
        var preview=new CapturePreview();
        preview.Replace(pair,session.NeedsRegistration);
        check(preview.Selected==pair[1]&&preview.HasPair,"failed variant offered first");
        preview.Show(true);
        preview.Show(false);
        session.Cancel();
        fail=false;
        session.Retry();
        session.Retry();
        check(session.PendingCount==0&&calls.SequenceEqual([pair[0],pair[1],pair[1]]),"retry only failed variant once across episode reset");
        preview.SetFavorite(pair[1],true);
        preview.SelectOther();
        check(preview.Selected==pair[0]&&preview.Starred(pair[0])&&preview.Starred(pair[1]),"a paired preview shares favorite state");
        check(preview.Dismiss()&&!preview.Dismiss()&&!preview.Open&&preview.Selected==null,"resume exactly once");
        var unpaired=pair.Select(s=>s with{GroupId=""}).ToArray();
        preview.Replace(unpaired,_=>false);
        preview.SetFavorite(unpaired[0],true);
        check(!preview.Starred(unpaired[1]),"independent frames never share favorite state by time");
        preview.Replace(pair,session.NeedsRegistration);
        preview.Show(false);
        check(!preview.Dismiss(),"original pause kept");
        preview.Replace(pair,session.NeedsRegistration);
        preview.Show(true);
        preview.Reset();
        check(!preview.Dismiss()&&!preview.Starred(pair[1]),"closing or changing episodes retires resume intent and favorite indicators");
    }
}
