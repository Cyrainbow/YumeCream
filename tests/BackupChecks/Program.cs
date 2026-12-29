using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using AnimeDesk;
using Microsoft.Data.Sqlite;

if(args.Length==0)throw new ArgumentException("Provide an isolated output directory, --exports isolated-directory or --legacy restore|reopen backup.zip isolated-directory.");
if(args[0]=="--legacy"){
    LegacyChecks.Run(args[1..]);
    return;
}
if(args[0]=="--exports"){
    ExportChecks.Run(args[1]);
    return;
}

if(args[0]=="child"){
    using var childStore=new Store(args[1]);
    childStore.Restore(args[2]);
    Console.WriteLine("RESTORE_RETURNED");
    Thread.Sleep(Timeout.Infinite);
    return;
}

const string journal=".restore-pending.json";
string run=Directory.CreateDirectory(Path.Combine(args[0],"cases-"+Guid.NewGuid().ToString("N"))).FullName;
Console.WriteLine(run);
string source=Path.Combine(run,"source");
string backup=Path.Combine(run,"incoming.zip");
using(var store=new Store(source)){
    Write(source,"images/cover.png","new cover");
    Write(source,"images/legacy.png/more.png","nested");
    Write(source,"shots/new.png","new capture");
    Write(source,"shots/nested/extra.png","extra capture");
    store.Save(new(){Seasons=[new(){Id="new",Name="New",Draft=new string('x',4<<20)}],
        Prefs=new(){AutoMetadata=true,ImportMetadata=true,AutoDiscovery=true,AutoCalendar=true,NotifyAiring=true,NotifyFinale=true,NotifyLocal=true,
            ProxyMode="手动",ProxyEndpoint="http://localhost:8080",External="fixture.exe",BackupFolder="example",WatchFolders=true,Resume=true}});
    store.Backup(backup);
    var folder=Directory.CreateDirectory(Path.Combine(run,"automatic")).FullName;
    var old=Path.Combine(folder,"AnimeDesk-auto-2020-01-01.zip");
    File.Copy(backup,old);
    store.AutoBackup(folder);
    var current=Directory.GetFiles(folder,"YumeCream-auto-*.zip").Single();
    if(!File.Exists(old)||store.Preview(old)!=store.Preview(current))throw new Exception("Automatic backup rename failed");
    using(var portable=new Store(Path.Combine(run,"portable"))){
        portable.Save(new(){Seasons=[new(){Name="Portable"}]});
        portable.AutoBackup(folder);
        portable.AutoBackup(folder);
        store.AutoBackup(folder);
        var daily=Directory.GetFiles(folder,"YumeCream-auto-*.zip");
        Assert(daily.Length==2 && File.Exists(current),"daily backups from two profiles must coexist");
        var other=daily.Single(p=>p!=current);
        File.WriteAllText(other,"user file");
        try{portable.AutoBackup(folder);throw new Exception("overlapping user file was silently accepted");}
        catch(IOException ex)when(ex.Message=="今日的备份文件名已被占用，请检查备份目录。"){}
        Assert(File.ReadAllText(other)=="user file","overlapping user file overwritten");
    }
    Console.WriteLine("PASS YumeCream automatic backup and retained legacy ZIP");
}

{
    string data=Path.Combine(run,"rotation-data"),folder=Path.Combine(run,"rotation");
    using var store=new Store(data);
    var state=new LibraryState{Seasons=[new(){Name="Before"}]};
    store.Save(state);
    var payload=Path.Combine(data,"shots","sample.png");
    Directory.CreateDirectory(Path.GetDirectoryName(payload)!);
    File.WriteAllBytes(payload,new byte[2<<20]);
    string[] Queue(bool automatic)=>Directory.GetFiles(folder,automatic?"修改前-自动-*.zip":"修改前-操作-*.zip");
    void Snapshot(bool automatic)=>store.BackupBeforeChangeAsync(folder,automatic).GetAwaiter().GetResult();
    Snapshot(false);
    var original=Queue(false).Single();
    var namedCopy=original[..^36]+Guid.NewGuid().ToString("N")+".zip";
    File.Copy(original,namedCopy);
    var manual=Path.Combine(folder,"修改前-20261201-030405-000.zip");
    File.Copy(backup,manual);
    var unrelated=original[..^36]+Guid.NewGuid().ToString("N")+".zip";
    File.WriteAllText(unrelated,"Do not delete");
    for(int i=1;i<=6;i++){
        state.Seasons[0].Name="Version "+i;
        store.Save(state);
        Snapshot(false);
    }
    var before=Queue(false);
    Assert(!File.Exists(original)&&before.Length==7&&File.Exists(namedCopy)&&
        File.ReadAllText(unrelated)=="Do not delete"&&File.Exists(manual),"managed/manual/legacy file separation");
    for(int i=0;i<5;i++)Snapshot(true);
    var automatic=Queue(true);
    Assert(automatic.Length==3&&before.All(File.Exists),"independent background and user snapshot limits");
    using(var locked=File.Open(payload,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
        try{Snapshot(true);throw new Exception("backup succeeded with an unreadable asset");}
        catch(IOException){}
    }
    try{
        store.BackupBeforeChangeAsync(folder,true,new CancellationToken(true)).GetAwaiter().GetResult();
        throw new Exception("cancelled snapshot ran");
    }catch(OperationCanceledException){}
    Assert(automatic.All(File.Exists)&&Queue(true).Length==3&&!Directory.EnumerateFiles(folder,"*.tmp").Any(),
        "failed or cancelled snapshot rotated a good rollback point");
    using(var restored=new Store(Path.Combine(run,"rotation-recovery"))){
        Assert(restored.Restore(automatic[0]).Seasons.Single().Name=="Version 6","restore from managed snapshot");
    }
    Console.WriteLine("PASS rollback rotation, unrelated and legacy files, failed/cancelled writes, restore");
}

if (OperatingSystem.IsWindows()) {
    // A short library path can exceed MAX_PATH when a restore creates a staging folder.
    string deep=run;
    while(deep.Length<266) deep=Path.Combine(deep,"本地资料 与备份-0123456789");
    var copy=Path.Combine(deep,"备份.zip");
    using(var store=new Store(deep)){
        store.Restore(backup);
        Assert(store.Load().Seasons.Single().Id=="new","long-path restore failed");
        store.Backup(copy);
        Assert(!string.IsNullOrEmpty(store.Preview(copy)),"long-path backup preview failed");
    }
    using(var reopened=new Store(deep)){
        Assert(reopened.Load().Seasons.Single().Id=="new","long-path reopen failed");
        Assert(File.ReadAllText(Path.Combine(deep,"images/cover.png"))=="new cover","long-path asset lost");
    }
    AssertClean(deep);
    Console.WriteLine("PASS backup, preview, restore and reopen beyond 260 characters in a Chinese path");
}

string corrupt=Path.Combine(run,"corrupt.zip");
File.Copy(backup,corrupt);
using(var zip=ZipFile.Open(corrupt,ZipArchiveMode.Update)){
    var entry=zip.GetEntry("images/cover.png")!;
    entry.Delete();
    using var text=new StreamWriter(zip.CreateEntry("images/cover.png").Open());
    text.Write("tampered!");
}
string damageRoot=Seed("hash-rejected");
using(var store=new Store(damageRoot)){
    Expect<InvalidDataException>(()=>store.Preview(corrupt));
    Expect<InvalidDataException>(()=>store.Restore(corrupt));
}
CheckOld(damageRoot);
Assert(!Directory.Exists(Path.Combine(damageRoot,"backups")),"corrupt input reached backup stage");
Console.WriteLine("PASS corruption rejected before touching current library");

string writeFailure=Seed("backup-replace-denied");
string protectedZip=Path.Combine(run,"protected.zip");
using(var store=new Store(writeFailure)){
    store.Backup(protectedZip);
    var original=File.ReadAllBytes(protectedZip);
    using(var occupied=new FileStream(protectedZip,FileMode.Open,FileAccess.Read,FileShare.Read))
        Expect<UnauthorizedAccessException>(()=>store.Backup(protectedZip));
    Assert(original.SequenceEqual(File.ReadAllBytes(protectedZip)),"backup publication damaged existing file");
    Assert(!Directory.EnumerateFiles(run,"protected.zip.*.tmp").Any(),"failed backup temporary archive not removed");
}
Console.WriteLine("PASS backup destination write denied leaves previous ZIP intact");

string full=Seed("sqlite-full");
using(var store=new Store(full)){
    var db=(SqliteConnection)typeof(Store).GetField("db",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(store)!;
    using var cmd=db.CreateCommand();
    cmd.CommandText="PRAGMA page_count;";
    var pages=(long)cmd.ExecuteScalar()!;
    cmd.CommandText=$"PRAGMA max_page_count={pages};";
    Assert((long)cmd.ExecuteScalar()! == pages,"could not apply SQLite disk limit");
    var error=Expect<SqliteException>(()=>store.Restore(backup));
    Assert(error.SqliteErrorCode==13,$"expected SQLITE_FULL, got {error.SqliteErrorCode}");
}
CheckOld(full);
CheckSnapshot(full);
Console.WriteLine("PASS SQLITE_FULL rolls back replaced, added, and removed assets plus file-to-directory changes");

string interrupted=Seed("killed-before-commit");
using(var db=OpenRaw(interrupted))using(var tx=db.BeginTransaction()){
    using var process=StartRestore(interrupted);
    try{
        AwaitFile(interrupted,"images/legacy.png/more.png",process);
        AwaitFile(interrupted,"shots/nested/extra.png",process);
        Assert(File.Exists(Path.Combine(interrupted,journal)),"restore moves were not journaled");
        Assert(!File.Exists(Path.Combine(interrupted,"shots/old.png")),"interruption did not reach asset movement");
    }finally{
        StopChild(process);
    }
    tx.Rollback();
}
using(var blocked=new FileStream(Path.Combine(interrupted,"images/cover.png"),FileMode.Open,FileAccess.Read,FileShare.Read)){
    bool recoveryFailed=false;
    try{using var observer=new Store(interrupted);}
    catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){recoveryFailed=true;}
    Assert(recoveryFailed&&File.Exists(Path.Combine(interrupted,journal)),"a blocked rollback did not preserve the journal for retry");
}
Write(interrupted,"shots/nested/desktop.ini","unmanaged");
CheckOld(interrupted);
Assert(File.ReadAllText(Path.Combine(interrupted,"shots/nested/desktop.ini"))=="unmanaged"&&
    !File.Exists(Path.Combine(interrupted,"shots/nested/extra.png")),"recovery must preserve unrelated directory contents");
CheckSnapshot(interrupted);
using(var store=new Store(interrupted)){
    var state=store.Restore(backup);
    Assert(state.Seasons.Single().Id=="new","retry did not restore incoming DB");
    var settings=state.Prefs;
    Assert(!settings.AutoMetadata&&settings.ImportMetadata==false&&!settings.AutoCalendar&&!settings.AutoDiscovery&&!settings.NotifyAiring&&
        !settings.NotifyFinale&&!settings.NotifyLocal&&!settings.Resume&&!settings.WatchFolders&&
        settings.ProxyMode=="系统"&&settings.ProxyEndpoint==""&&settings.External==""&&settings.BackupFolder=="",
        "restored JSON reenabled a sensitive option");
}
Console.WriteLine("PASS killed child rolls back after a second interrupted recovery and restores on retry with sensitive options reset");

string committed=Seed("killed-after-commit");
using(var db=OpenRaw(committed))using(var tx=db.BeginTransaction()){
    using var process=StartRestore(committed);
    try{
        AwaitFile(committed,"images/legacy.png/more.png",process);
        using var denyDelete=new FileStream(Path.Combine(committed,journal),FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        tx.Rollback();
        var returned=process.StandardOutput.ReadLineAsync();
        Assert(returned.Wait(TimeSpan.FromSeconds(10))&&returned.Result=="RESTORE_RETURNED","child did not return successful restore");
        Assert(File.Exists(Path.Combine(committed,journal)),"cleanup was expected to be blocked");
    }finally{
        StopChild(process);
    }
}
using(var store=new Store(committed)){
    Assert(store.Load().Seasons.Single().Id=="new","committed database was rolled back");
    Assert(File.ReadAllText(Path.Combine(committed,"images/cover.png"))=="new cover"&&
        File.ReadAllText(Path.Combine(committed,"images/legacy.png/more.png"))=="nested"&&
        !File.Exists(Path.Combine(committed,"shots/old.png"))&&File.Exists(Path.Combine(committed,"shots/new.png")),
        "reopen reverted committed assets");
}
AssertClean(committed);
CheckSnapshot(committed);
Console.WriteLine("PASS killed child after SQLite commit preserves new data and cleans pending restore on reopen");

string Seed(string name)
{
    var dir=Path.Combine(run,name);
    using var store=new Store(dir);
    store.Save(new(){Seasons=[new(){Id="old",Name="Old"}]});
    Write(dir,"images/cover.png","old cover");
    Write(dir,"images/legacy.png","original file");
    Write(dir,"shots/old.png","old capture");
    Write(dir,"shots/video.mkv","unmanaged video");
    Write(dir,"player.json","{}");
    return dir;
}

void CheckOld(string dir)
{
    using var store=new Store(dir);
    Assert(store.Load().Seasons.Single().Id=="old","old SQLite library did not survive");
    Assert(File.ReadAllText(Path.Combine(dir,"images/cover.png"))=="old cover","old cover lost");
    Assert(File.ReadAllText(Path.Combine(dir,"images/legacy.png"))=="original file","old file with incoming directory name lost");
    Assert(File.ReadAllText(Path.Combine(dir,"shots/old.png"))=="old capture","old capture lost");
    Assert(File.ReadAllText(Path.Combine(dir,"shots/video.mkv"))=="unmanaged video","unmanaged video was touched");
    Assert(File.ReadAllText(Path.Combine(dir,"player.json"))=="{}","player settings lost");
    Assert(!File.Exists(Path.Combine(dir,"shots/new.png")),"incoming capture leaked into old library");
    AssertClean(dir);
}

void AssertClean(string dir)
{
    Assert(!File.Exists(Path.Combine(dir,journal)),"resolved journal still present");
    Assert(!Directory.EnumerateDirectories(dir,".restore-*").Any(),"resolved restore workspace still present");
}

void CheckSnapshot(string dir)
{
    var snapshot=Directory.EnumerateFiles(Path.Combine(dir,"backups"),"恢复前-*.zip").Single();
    var undoDir=Path.Combine(run,Path.GetFileName(dir)+"-snapshot");
    using var undo=new Store(undoDir);
    undo.Restore(snapshot);
    Assert(undo.Load().Seasons.Single().Id=="old"&&File.ReadAllText(Path.Combine(undoDir,"images/cover.png"))=="old cover"&&
        File.Exists(Path.Combine(undoDir,"shots/old.png")),"pre-restore snapshot is not recoverable");
}

Process StartRestore(string dir)
{
    var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,
        RedirectStandardOutput=true,RedirectStandardError=true};
    if(string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath),"dotnet",StringComparison.OrdinalIgnoreCase))
        info.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    foreach(var arg in new[]{"child",dir,backup})info.ArgumentList.Add(arg);
    return Process.Start(info)!;
}

static void StopChild(Process process)
{
    if(!process.HasExited)process.Kill();
    Assert(process.WaitForExit(10000),"child restore process did not stop");
}

static SqliteConnection OpenRaw(string dir)
{
    var con=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(dir,"library.sqlite3"),Pooling=false}.ToString());
    con.Open();
    return con;
}

static void AwaitFile(string dir,string name,Process process)
{
    var watch=Stopwatch.StartNew();
    while(!File.Exists(Path.Combine(dir,name))&&watch.Elapsed<TimeSpan.FromSeconds(10)&&!process.HasExited)Thread.Sleep(5);
    Assert(File.Exists(Path.Combine(dir,name)),process.HasExited?process.StandardError.ReadToEnd():"restore did not move the expected asset");
}

static T Expect<T>(Action action) where T:Exception
{
    try{action();}
    catch(T ex){return ex;}
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

static void Write(string dir,string name,string text)
{
    var target=Path.Combine(dir,name);
    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
    File.WriteAllText(target,text);
}

static void Assert(bool ok,string message)
{
    if(!ok)throw new InvalidOperationException(message);
}
