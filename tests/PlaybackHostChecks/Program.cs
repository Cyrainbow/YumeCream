using AnimeDesk;
using YumeCream.Mini;
using static AnimeDesk.PlaybackSelection;

int count=0;
void Check(bool ok,string name)
{
    if(!ok)throw new InvalidOperationException(name);
    count++;
}

Check(SubtitleLanguage.DetectCodepage("ASCII"u8)=="" && SubtitleLanguage.DetectCodepage("字幕です"u8)=="","Unicode subtitles");
foreach(var bom in new[]{"EFBBBF","FFFE","FEFF","FFFE0000","0000FEFF"})
    Check(SubtitleLanguage.DetectCodepage(Convert.FromHexString(bom+"FF"))=="","subtitle BOM "+bom);
// 你好，今天真是个好天气！ / 你好，今天真是個好天氣！ / こんにちは、アニメが好きです。
byte[] Dialogue(string hex)=>[.. "Dialogue: 0,0:00:01.00,0:00:03.00,Default,,0,0,0,,"u8,.. Convert.FromHexString(hex),13,10];
Check(SubtitleLanguage.DetectCodepage(Dialogue("C4E3BAC3A3ACBDF1CCECD5E6CAC7B8F6BAC3CCECC6F8A3A1"))=="gb18030","GBK dialogue");
Check(SubtitleLanguage.DetectCodepage(Dialogue("81308130"))=="gb18030","GB18030 four bytes");
Check(SubtitleLanguage.DetectCodepage(Dialogue("A741A66EA141A4B5A4D1AF75AC4FADD3A66EA4D1AEF0A149"))=="big5","Big5 dialogue");
Check(SubtitleLanguage.DetectCodepage(Dialogue("82B182F182C982BF82CD81418341836A838182AA8D4482AB82C582B78142"))=="cp932","Shift-JIS dialogue");
Check(SubtitleLanguage.DetectCodepage(Dialogue("B1C6D2"))=="cp932","half-width katakana");
Check(SubtitleLanguage.DetectCodepage([0x81,0x80],"foo.big5.ass")=="cp932","invalid Big5 trail defeats hint");
Check(SubtitleLanguage.DetectCodepage("字幕"u8,"foo.gbk.ass")=="","UTF-8 overrides filename");
Check(SubtitleLanguage.DetectCodepage(Dialogue("B6C0B6C5"),"foo.sjis.srt")=="cp932","half-width katakana");
Check(SubtitleLanguage.DetectCodepage(Dialogue("B6C0B6C581308130"),"foo.sjis.srt")=="gb18030","invalid candidate gets no hint");
foreach(var (hint,expected) in new[]{("big5","big5"),("gbk","gb18030"),("jp","cp932")})
    Check(SubtitleLanguage.DetectCodepage([0xa4,0xa4],"foo."+hint+".ass")==expected,"subtitle hint "+hint);
var sample=new byte[65536];
for(int n=1;n<=3;n++){
    "𠀀"u8[..n].CopyTo(sample.AsSpan(sample.Length-n));
    Check(SubtitleLanguage.DetectCodepage(sample)=="","partial UTF-8 scalar "+n);
}
sample[^1]=0xff;
Check(SubtitleLanguage.DetectCodepage(sample)!="","invalid UTF-8 at boundary");
var subtitlePath=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".srt");
using(var stream=new FileStream(subtitlePath,FileMode.CreateNew,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete,
    4096,FileOptions.DeleteOnClose)){
    stream.Write("1\r\n00:00:01,000 --> 00:00:03,000\r\n"u8);
    stream.Write(Convert.FromHexString("A741A66EA149"));
    stream.Flush();
    Check(SubtitleLanguage.DetectCodepage(subtitlePath)=="big5","shared SRT file");
    stream.Position=0;
    stream.Write(new byte[65536]);
    stream.WriteByte(0xff);
    stream.Flush();
    Check(SubtitleLanguage.DetectCodepage(subtitlePath)=="","limit subtitle probe to 64 KiB");
}
Check(SubtitleLanguage.DetectCodepage(subtitlePath)=="","missing subtitle");

var state=new LibraryState();
var season=new Season{Name="Test",Status="看完",Manual=true};
state.Seasons.Add(season);
Episode Add(int number,string kind="正片")
{
    var episode=new Episode{Number=number,Kind=kind,Files=[new MediaFile{Path=$"{kind}-{number}.mkv"}]};
    season.Episodes.Add(episode);
    return episode;
}
var first=Add(1);
var second=Add(2);
var fourth=Add(4);
var pending=Add(5);
pending.Files[0].Pending=true;
var lost=Add(6);
lost.Files[0].Problem="missing";
var special=Add(1,"SP");
var file=first.Files[0];
var preferred=new MediaFile{Path="alternate.mkv"};
first.Files.Add(preferred);
first.PreferredFileId=preferred.Id;
file.Position=40;
file.Duration=100;
file.UpdatedUtc=DateTime.UtcNow;
PlaybackQueue Build(Episode? selected=null,MediaFile? choice=null)
    =>PlaybackQueue.Create(season,selected,choice,e=>e.Number.ToString(),out var error)??throw new Exception(error);

var queue=Build();
Check(queue.Start.File==file&&queue.Items[0].ResumeSeconds==35,"resume exact cut with rewind");
Check(Build(first).Start.File==preferred&&Build(first,file).Start.File==file,"explicit selection wins");
Check(StartupTarget(state)?.File==file,"startup respects watched version");
Check(queue.Items.Count==3&&queue.Items[0].CanAutoNext&&!queue.Items[1].CanAutoNext,"missing, pending, gap");
Check(Build(special).Items.Count==1&&!Build(special).Items[0].CanAutoNext,"separate episode types");
Check(Build(pending).Start.File==pending.Files[0]&&!Build(pending).Items[2].CanAutoNext,"pending only by hand");
Check(PlaybackQueue.Create(season,first,second.Files[0],_=>"",out _)==null,"unrelated file rejected");
Check(PlaybackQueue.Create(season,lost,null,_=>"",out _)==null,"missing file rejected");

int saved=0,flushed=0;
void Checkpoint(Season s,WatchSession session){Check(s==season,"checkpoint season");flushed++;}
void Save()=>saved++;
var point=new PlaybackPoint(0,40,true,1,"",false,0,true,false,[],file.Id,"watch-1");
Check(queue.Resolve(state,point)?.Episode==first&&queue.Resolve(state,point with{Index=1})==null&&
    queue.Resolve(state,point with{Index=-1})==null,"handoff requires matching queue position and file");
var priorId=second.Files[0].Id;
second.Files[0].Id=file.Id;
var legacy=Build();
Check(legacy.Resolve(state,point with{Index=1})?.Episode==second&&legacy.Resolve(state,legacy.Items[1])?.Episode==second,
    "a duplicated legacy file ID cannot redirect handoff to episode one");
second.Files[0].Id=priorId;
var recorder=new WatchRecorder(state,queue,false,null,Checkpoint,Save);
PlayerProgress Sample(double from,double to)=>new(queue.Items[0],to,100,to-from,from,to,true,false,point.SessionId);
recorder.Report(Sample(40,41));
Check(state.History.Count==1&&state.History[0].Seconds==1&&flushed==1,"first checkpoint");
var resumed=new WatchRecorder(state,queue,false,point,Checkpoint,Save);
resumed.Report(Sample(41,42));
Check(file.Position==42&&state.History.Count==1&&state.History[0].Seconds==2,"single history row on restore");
Check(season.Status=="看完"&&season.Manual,"manual completion");

var mini=new MiniTimeline(queue.Items,point with{Position=42},false);
var clip=mini.CreateClip(["first.srt"],"");
Check(clip.AutoNext&&clip.Path==file.Path&&clip.Start==42,"only current file sent");
mini.Receive(new("loaded",0,42,100,true),10000,false,out _);
mini.Receive(new("progress",0,43,100,true,Preferred:"unknown.srt"),11000,false,out var progress);
Check(progress is {Elapsed:1,From:42,To:43,SessionId:"watch-1"}&&mini.Point.Preferred=="","bounded sample and sidecar");
resumed.Report(progress!);
Check(state.History.Count==1&&state.History.Single().Seconds==3,"mini reuses normal session");
mini.Receive(new("progress",0,88,100,true),12000,false,out var seek);
Check(seek is {Elapsed:0,From:88},"no watch time for seek");
mini.Receive(new("hidden",0,88,100,false),12100,true,out var hide);
Check(hide is {Flush:true,Elapsed:0}&&!mini.Point.Playing,"pause on hide");
bool next=mini.Receive(new("next",0,100,100,false,true),13000,true,out var final);
Check(next&&final?.Item.Id==file.Id&&final.Ended&&mini.Point.FileId==second.Files[0].Id,"final sample before next");
Check(!mini.Point.Playing&&mini.Point.SessionId!=point.SessionId&&mini.Point.Sidecars.Length==0,"hidden handoff clears sidecars");
Check(!mini.Receive(new("next",0,100,100),13001,false,out var stale)&&stale==null,"stale episode ignored");
mini.Receive(new("progress",1,55,100,true),13002,false,out var early);
Check(early==null&&mini.Point.Position==0,"ignore samples before next clip loads");
mini.Receive(new("loaded",1,0,100,true),14000,false,out _);
mini.Receive(new("progress",1,1,100,true),15000,false,out var moved);
Check(moved is {Elapsed:1,From:0},"fresh timing after advance");
var beforeInvalid=mini.Point;
foreach(var value in new[]{double.NaN,double.PositiveInfinity,double.NegativeInfinity}){
    mini.Receive(new("progress",1,2,value,true),15300,false,out var badDuration);
    mini.Receive(new("progress",1,value,100,true),15600,false,out var badPosition);
    Check(badDuration==null&&badPosition==null&&mini.Point==beforeInvalid,"ignore non-finite progress");
}
mini.Receive(new("progress",1,2,100,true,Speed:double.NaN),16000,false,out var valid);
Check(valid is {Elapsed:1,To:2}&&mini.Point.Rate==beforeInvalid.Rate,"invalid speed preserves rate and timing");

var privateTimeline=new MiniTimeline(queue.Items,point,true);
privateTimeline.Receive(new("hidden",0,52,100,false),18000,true,out var privateProgress);
Check(privateProgress==null&&privateTimeline.Point.Position==52,"private handoff in memory only");
foreach(string selected in new[]{"@2","traditional.srt","added.ass"}){
    var selectedPoint=point with{Preferred=selected,SubHidden=true,Sidecars=["traditional.srt","added.ass"]};
    using var exchange=new MiniHandoff(queue.Items,selectedPoint,true,_=>throw new InvalidOperationException());
    var initial=await exchange.PrepareAsync("",(_,_)=>["default.srt"]);
    Check(initial is {SubHidden:true}&&initial.Preferred==selected,"hidden handoff carries the chosen subtitle");
    foreach(string kind in new[]{"loaded","progress","hidden","return"}){
        exchange.Receive(new(kind,0,42,100,SubHidden:true),18000,false);
        Check(exchange.Point.SubHidden&&exchange.Point.Preferred==selected,"hidden track survives an empty "+kind+" sample");
    }
    exchange.Receive(new("progress",0,43,100,Preferred:"default.srt"),18500,false);
    exchange.Receive(new("progress",0,43,100,SubHidden:true),18600,false);
    Check(exchange.Point is {SubHidden:true,Preferred:"default.srt"}&&!exchange.SaveFailed,"last mini selection wins in memory");
    exchange.Receive(new("next",0,100,100,SubHidden:true),19000,false);
    exchange.Receive(new("return",0,44,100,Preferred:selected),19100,false);
    var following=await exchange.PrepareAsync("",(_,_)=>["next.srt"]);
    Check(following is {Index:1,Preferred:"",SubHidden:true,Subtitles:["next.srt"]},"next keeps visibility only and ignores late selections");
}
var crowded=point with{Preferred="chosen.srt",SubHidden=true,
    Sidecars=[..Enumerable.Range(1,12).Select(i=>i+".srt"),"chosen.srt"]};
using(var exchange=new MiniHandoff(queue.Items,crowded,true,_=>throw new InvalidOperationException())){
    var item=await exchange.PrepareAsync("",(_,_)=>[]);
    Check(item?.Subtitles.Length==12&&item.Subtitles.Contains("chosen.srt"),"explicit sidecar remains within the handoff limit");
    exchange.Receive(new("return",0,44,100,Preferred:"unknown.srt",SubHidden:true),18200,false);
    Check(exchange.Point.Preferred!="unknown.srt","hidden handoff cannot introduce an unapproved sidecar");
}
var privateRecorder=new WatchRecorder(state,queue,true,point,Checkpoint,Save);
privateRecorder.Report(Sample(43,44) with{Ended=true});
Check(file.Position==43&&!file.EndedNaturally&&flushed==2,"private player cannot mutate end state");
state.Prefs.Private=true;
resumed.Report(Sample(43,44));
state.Prefs.Private=false;
Check(file.Position==43&&saved==0&&flushed==2,"live privacy check");

var root=Path.GetFullPath("test-profile");
var registry=new CaptureRegistry(state,queue,root,new GalleryArchive(state.Captures,Save));
var path=Path.Combine("shots","frame.png");
var frame=new PlayerCapture(queue.Items[0],43,Path.Combine(root,path),false);
registry.Register(frame);
var shot=state.Captures.Single();
Check(shot.Path==path&&shot.SeasonId==season.Id&&shot.EpisodeId==first.Id&&shot.FileId==file.Id,"relative screenshot record");
Check(registry.ToggleFavorite(frame)&&shot.Favorite&&saved==2,"capture favorite");
var failingGallery=new GalleryArchive(state.Captures,()=>throw new IOException());
try{failingGallery.ToggleFavorite(failingGallery.ForSeason(season.Id).Single());throw new Exception("missing failure");}
catch(IOException){Check(shot.Favorite,"rollback failed favorite");}
Check(state.History.Single().Seconds==3&&file.Position==43,"screenshots never write playback");
state.History.Clear();
resumed.Report(Sample(43,44));
Check(state.History.Count==0&&flushed==2&&saved==3,"deleted history stays deleted");
state.Seasons.Remove(season);
resumed.Report(Sample(44,45));
Check(file.Position==44&&queue.Resolve(state,point)==null,"ignore detached season");
try{registry.Register(frame);throw new Exception("accepted a detached screenshot");}
catch(InvalidOperationException){Check(state.Captures.Count==1&&saved==3,"detached screenshot cannot write");}
state.Seasons.Add(season);
file.Path="replacement.mkv";
Check(queue.Resolve(state,queue.Items[0])==null,"reject path changes");
file.Path=queue.Items[0].Path;
first.Files.Remove(file);
resumed.Report(Sample(44,45));
Check(file.Position==44&&queue.Resolve(state,queue.Items[0])==null,"ignore detached file");
OwnershipChecks.Run(Check);
GalleryChecks.Run(Check);
GalleryCatalogChecks.Run(Check);
await OpenChecks.Run(Check);
using(var exchange=new MiniHandoff(queue.Items,point,false,_=>throw new IOException())){
    var update=exchange.Presentation(new(){ReturnMode="pause"},new(){ReturnMode="play",Width=460});
    Check(update is {Width:460,ReturnMode:"pause"},"child cannot opt into audible return");
    using var gate=new ManualResetEventSlim();
    var old=exchange.PrepareAsync("",(_,token)=>{gate.Wait(token);return ["stale"];});
    var current=await exchange.PrepareAsync("",(_,_)=>["ok","OK"]);
    gate.Set();
    Check(await old==null&&current?.Subtitles.SequenceEqual(["ok"])==true,"superseded sidecars are ignored");
    exchange.Receive(new("progress",0,53,100,true),18001,false);
    Check(exchange.SaveFailed,"failed checkpoint reaches coordinator");
}
var cancelled=new MiniHandoff(queue.Items,point,true,_=>throw new Exception());
Check(cancelled.Presentation(new(),new())==null,"private child cannot save appearance");
var abandoned=cancelled.PrepareAsync("",(_,ct)=>{ct.WaitHandle.WaitOne(2000);return ["stale"];});
cancelled.Dispose();
Check(await abandoned==null&&!cancelled.Receive(new("next",0),19000,false),"retired session cannot reopen a clip");
var guard=new MiniHideGuard();
var audible=new MiniSettings{ReturnMode="play"};
Check(guard.ReturnMode(audible)=="play","a normal mini return respects the explicit audio preference");
var cancelledHide=guard.Begin();
guard.Cancel();
Check(guard.ReturnMode(audible)=="pause"&&guard.ReturnMode(audible with{ResumeOnShow=true})=="play",
    "show during a pending return respects privacy pause and explicit opt-in");
Check(guard.Pending==0&&!guard.Acknowledge(cancelledHide),"show cancels the hide watchdog");
Check(guard.ReturnMode(audible)=="play","an acknowledged hide permits a later deliberate return");
var firstHide=guard.Begin();
var lastHide=guard.Begin();
Check(!guard.Acknowledge(firstHide)&&!guard.Acknowledge(0)&&guard.Pending==lastHide,
    "late acknowledgement and spontaneous hide cannot cancel new watchdog");
Check(guard.ReturnMode(audible)=="pause","late replies never release the newest privacy hold");
Check(guard.Acknowledge(lastHide)&&!guard.Acknowledge(lastHide)&&guard.Pending==0,
    "only the current hide can satisfy the watchdog once");
count+=FrameInspectionChecks.Run();
await CaptureSessionChecks.Run(Check);
Console.WriteLine($"PASS {count} playback host checks without UI, database or native decoder");
