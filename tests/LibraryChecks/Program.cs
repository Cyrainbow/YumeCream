using AnimeDesk;
using System.IO.Compression;
using System.Xml.Linq;
using System.Text.Json;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

// All ownership suites use the same seed range and replay arguments.
int baseSeed=1227,roundCount=3;
for(int i=0;i<args.Length;i++){
    if(args[i] is not ("--seed" or "--rounds"))continue;
    var option=args[i++];
    if(i==args.Length||!int.TryParse(args[i],out int value)||option=="--rounds"&&value<1){
        Console.Error.WriteLine("Expected --seed <integer> --rounds <positive integer>");
        return 1;
    }
    if(option=="--seed")baseSeed=value;else roundCount=value;
}

int tests=0,failed=0;
void Assert(bool ok,string message)
{
    if(!ok){failed++;Console.Error.WriteLine("FAIL "+message);}
    tests++;
}
void Parse(string path,string title,int season,double ep,string kind="正片")
{
    var result=MediaNames.Parse(path);
    Assert(result.Title==title&&result.Season==season&&result.Number==ep&&result.Kind==kind&&!result.Ambiguous,path+" → "+result);
}
Parse(@"E:\Anime\[ANi] Sousou no Frieren - 01 [1080P].mkv","Sousou no Frieren",1,1);
Parse(@"E:\Anime\[Group] Example S02E03 [1080p][HEVC].mkv","Example",2,3);
Parse(@"E:\Anime\星海\第二季\04.mp4","星海",2,4);
Parse(@"E:\Anime\[组] 86 - 01 [10bit].mkv","86",1,1);
Parse(@"E:\Anime\星海\NCOP01.mkv","星海",1,1,"NCOP");
Parse(@"E:\Anime\星海\SP01.mkv","星海",1,1,"SP");
Parse(@"E:\Anime\星海\OVA02.mkv","星海",1,2,"OVA");
Parse(@"E:\Anime\星海\剧场版.mkv","星海",1,1,"剧场版");
Parse(@"E:\Anime\星海 第二季 第12话 [720p].mkv","星海",2,12);
Parse(@"E:\Anime\[喵萌奶茶屋] [星海] [07v2] [1080p] [ABCD1234].mkv","星海",1,7);
Parse(@"E:\Anime\星海 - 05.5 [1080p].mkv","星海",1,5.5);
Parse(@"E:\Anime\星海.S02E05.1080p.WEB-DL.mkv","星海",2,5);
Parse(@"E:\Anime\星海\Season 3\02.mkv","星海",3,2);
Assert(MediaNames.Parse(@"E:\Anime\星海 2025 [1080p].mkv").Ambiguous,"release year");
Assert(MediaNames.Parse(@"E:\Anime\星海 01-12 [1080p].mkv").Ambiguous,"collection");
Assert(MediaNames.Parse(@"E:\Anime\未识别标题 [1080p].mkv").Ambiguous,"uncertain");
RecognitionChecks.Run(Assert);
var test=new Season{Series="葬送的芙莉莲",Name="葬送的芙莉莲",Aliases=["Frieren","葬送のフリーレン"],Tags=["值得重温"]};
foreach(var q in new[]{"fulilian","芙莉莲","zsdfll","Fri-eren","葬送的芙丽莲","葬送の","值得重温"})
    Assert(LibraryScanner.Matches(test,q),"search "+q);
var tmp=Path.Combine(Path.GetTempPath(),"AnimeDesk-LibraryChecks-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tmp);
try{
    await SeasonScanChecks.Run(tmp,Assert);
    await GalleryFileChecks.Run(tmp,Assert);
    await GalleryRecoveryChecks.Run(tmp,Assert);
    await GalleryArchiveDeleteChecks.Run(tmp,Assert);
    await GalleryOrphanChecks.Run(tmp,Assert);
    await GalleryPictureChecks.Run(tmp,Assert);
    await GalleryBackupChecks.Run(tmp,Assert);
    await GalleryRotationChecks.Run(tmp,Assert);
    await GalleryArtworkChecks.Run(tmp,Assert);
    WatchChecks.Run(tmp,Assert);
    await RelinkChecks.Run(tmp,Assert);
    await SeasonSourceChecks.Run(tmp,Assert);
    var setup=Path.Combine(tmp,"setup");
    _=Store.SetupNetwork(setup);
    Assert(!Directory.Exists(setup),"installer network read never creates a profile");
    using(var write=new Store(setup)){
        var prefs=new LibraryState();
        prefs.Prefs.Offline=true;
        prefs.Captures.Add(new(){SeasonId="season",EpisodeId="episode",FileId="file",Path="shots/one.png"});
        prefs.Captures.Add(new(){SeasonId="season",EpisodeId="episode",FileId="file",Path="shots/ONE.png",Favorite=true});
        write.Save(prefs);
    }
    Assert(Store.SetupNetwork(setup).Offline,"setup honors offline mode");
    using(var reopen=new Store(setup)){
        var prefs=reopen.Load();
        Assert(prefs.Captures.Count==1&&prefs.Captures[0].Favorite,"restart folds duplicate rows and retains favorite");
        prefs.Prefs.Offline=false;
        prefs.Prefs.ProxyMode="自定义";
        prefs.Prefs.ProxyEndpoint="socks5://127.0.0.1:7890";
        reopen.Save(prefs);
    }
    Assert(Store.SetupNetwork(setup) is {Offline:false,ProxyMode:"自定义",ProxyEndpoint:"socks5://127.0.0.1:7890"},
        "installer only reads proxy settings");
    using(var againDb=new Store(setup))Assert(againDb.Load().Captures.Single().Favorite,"reopen repaired captures");
    File.WriteAllText(Path.Combine(setup,".restore-pending.json"),"{}");
    Assert(Store.SetupNetwork(setup).Offline,"pending restore blocks setup requests");
    await PresentationChecks.Run(tmp,Assert);
    await CoordinationChecks.Run(tmp,Assert);
    await FolderMonitorChecks.Run(tmp,Assert);
    await ShelfRecoveryChecks.Run(tmp,Assert);
    ArchiveChecks.Run(tmp,Assert);
    await ImportCommitChecks.Run(tmp,Assert);
    await FolderConflictChecks.Run(tmp,Assert);
    EpisodeAssignmentChecks.Run(tmp,Assert);
    MediaTransactionChecks.Run(tmp,Assert);
    await CorrectionPlanChecks.Run(tmp,Assert);
    await MigrationOwnershipChecks.Run(tmp,Assert);
    await TemporarySeasonChecks.Run(tmp,Assert);
    LegacyTimeChecks.Run(tmp,Assert);
    await ReplacementChecks.Run(tmp,Assert);
    await LinkMatrixChecks.Run(tmp,Assert);
    await LinkPreviewChecks.Run(tmp,Assert);
    await OwnershipSequenceChecks.Run(tmp,Assert);
    await NumberOriginChecks.Run(tmp,Assert);
    await DuplicatePathChecks.Run(tmp,Assert);
    await OverwriteChecks.Run(tmp,Assert);
    await OwnershipRandomChecks.Run(tmp,Assert,baseSeed,roundCount);
    PlaybackClaimChecks.Run(tmp,Assert);
    await PlaybackOwnershipChecks.Run(tmp,Assert);
    await LegacyFingerprintChecks.Run(tmp,Assert);
    await LegacyRandomChecks.Run(tmp,Assert,baseSeed,roundCount);
    await ContentCheckTests.Run(tmp,Assert);
    await ExtendedPathChecks.Run(tmp,Assert);
    await IdentityRandomChecks.Run(tmp,Assert,baseSeed,roundCount);
    BonusChecks.Run(tmp,Assert);
    await RecognitionChecks.Scan(tmp,Assert);
    var root=Directory.CreateDirectory(Path.Combine(tmp,"视频 目录")).FullName;
    var data=Directory.CreateDirectory(Path.Combine(tmp,"Data")).FullName;
    string Sample(string name,string content){var fn=Path.Combine(root,name);File.WriteAllText(fn,content);return fn;}
    var f1=Sample("[Group] Star S02E01 [1080p].mkv","identity01");
    var f2=Sample("[Group] Star S02E02 [1080p].mkv","identity02");
    // Run the real import orchestration on a separate library, without a UI or database.
    {
        var imports=new LibraryState();
        async Task<(string Report,List<Season> Added,bool FirstImport)> Import(string path,Season? target=null)
            =>LibraryImport.Apply(imports,await LibraryScanner.ScanAsync(imports,[path]),[path],target);
        var fresh=await Import(f1);
        var original=imports.Seasons.Single();
        Assert(fresh.FirstImport&&fresh.Added.Single()==original,"first import identifies metadata candidate");
        var again=await Import(f1);
        Assert(!again.FirstImport&&again.Added.Count==0,"duplicate import skips metadata and first-import prompt");
        var destination=new Season{Series="Assigned",Name="Assigned",Number=3};
        imports.Seasons.Add(destination);
        var sourceFile=original.Episodes.Single().Files.Single();
        original.Review="retain review";
        sourceFile.Position=37;
        imports.History.Add(new(){SeasonId=original.Id,FileId=sourceFile.Id});
        imports.Captures.Add(new(){SeasonId=original.Id,FileId=sourceFile.Id});
        var movedImport=await Import(f1,destination);
        Assert(movedImport.Added.Single()==destination&&destination.Episodes.Single().Files.Single()==sourceFile&&
            sourceFile.Position==37&&imports.History.Single().SeasonId==destination.Id&&
            imports.Captures.Single().SeasonId==destination.Id,"manual import moves file and preserves linked data");
        LibraryImport.RemoveEmpty(imports,original,destination);
        Assert(imports.Seasons.Contains(original)&&original.Review=="retain review","manual import protects existing notes");
        var linked=await Import(f2,destination);
        Assert(linked.Added.Single()==destination&&destination.Episodes.Count==2&&imports.Seasons.Count==2,
            "manual import keeps only the requested season and existing records");
    }
    Sample("Star S02E01 [720p].mkv","alt01");
    Sample("Star S02 SP01.mkv","sp");
    Sample("Star S02E03.mkv","");
    Sample("Star S02E04.srt","subtitles");
    var state=new LibraryState();
    async Task Scan(params string[] folders){
        var result=await LibraryScanner.ScanAsync(state,folders);
        LibraryScanner.Apply(state,result);
    }
    await Scan(root);
    await Scan(root,f1);
    Assert(state.Roots.Count==1&&state.Seasons.Count==1,"dedup root and season: "+JsonSerializer.Serialize(state));
    var s=state.Seasons.First();
    Assert(s.Episodes.Count==3,"regular and special");
    var one=s.Episodes.Single(e=>e.Kind=="正片"&&e.Number==1);
    Assert(one.Files.Count==2,"versions");
    var file=one.Files.Single(f=>f.Path==f1);
    var two=s.Episodes.Single(e=>e.Kind=="正片"&&e.Number==2);
    var session=new WatchSession();
    s.Finished=true;s.Total=2;
    Watch.Update(state,s,one,file,session,0,60,100,60);
    Assert(s.Status=="在看"&&file.Position==60&&session.Seconds==60,"autowatch");
    Watch.Update(state,s,one,file,session,0,40,100,40);
    Assert(!one.Watched,"no double count");
    Watch.Update(state,s,one,file,session,40,97,100,0);
    Assert(!one.Watched,"seek");
    Watch.Update(state,s,one,file,session,45,95,100,50);
    Assert(one.Watched&&s.Status=="在看","episode finished");
    Watch.Update(state,s,two,two.Files[0],new(),0,91,100,91);
    Assert(s.Status=="看完","season finished");
    s.Manual=true;
    var before=JsonSerializer.Serialize(state);
    Watch.Update(state,s,one,file,new(),0,2,100,2,true);
    Assert(JsonSerializer.Serialize(state)==before,"privacy");
    Watch.Update(state,s,one,one.Files.First(f=>f!=file),new(),0,81,100,81);
    Assert(s.Status=="看完"&&file.Position==95&&one.Watched,"manual lock + version");
    var backup=Path.Combine(tmp,"transfer.zip");
    s.Review="=1+2, \"长评\"\n第二行";s.Draft="草稿";s.Rating=8;
    s.Collections.Add("最喜欢");
    Directory.CreateDirectory(Path.Combine(data,"images"));
    File.WriteAllText(Path.Combine(data,"images","1.jpg"),"img");
    File.WriteAllText(Path.Combine(data,"player.json"),"{}");
    state.Prefs.Resume=true;
    state.Prefs.External=Path.Combine(tmp,"player.exe");
    state.Prefs.BackupFolder=tmp;
    using(var db=new Store(data)){
        db.Save(state);
        const string broken="A\uD800B\uDC00C😀";
        Assert(SearchIndex.Contains(broken,"abc")&&MediaNames.Parse(broken+" S01E02.mkv").Number==2,"unpaired surrogate recognition");
        var export=new LibraryState{Seasons=[new(){Name=broken,Score=8.5}]};
        var culture=System.Globalization.CultureInfo.CurrentCulture;
        try{
            System.Globalization.CultureInfo.CurrentCulture=new System.Globalization.CultureInfo("fr-FR");
            Store.Export(export,Path.Combine(tmp,"broken.csv"));
            Assert(File.ReadAllText(Path.Combine(tmp,"broken.csv")).Contains("\"8.5\""),"invariant CSV score");
        }finally{System.Globalization.CultureInfo.CurrentCulture=culture;}
        Store.Export(export,Path.Combine(tmp,"broken.xlsx"));
        using(var zip=ZipFile.OpenRead(Path.Combine(tmp,"broken.xlsx"))){
            using var sheet=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            Assert(XDocument.Load(sheet).Root!.Value.Contains("A_xD800_B_xDC00_C😀"),"only isolated surrogates escaped");
        }
        db.Backup(backup);db.AutoBackup();db.AutoBackup();
        Assert(Directory.GetFiles(Path.Combine(data,"backups")).Length==1,"auto dedup");
        foreach(var ext in new[]{"csv","xlsx","json","txt","md"})Store.Export(state,Path.Combine(tmp,"info."+ext));
        Assert(!File.ReadAllText(Path.Combine(tmp,"info.txt")).Contains("长评"),"share privacy");
        Assert(File.ReadAllText(Path.Combine(tmp,"info.csv")).Contains("'=1+2"),"formula protection");
        using(var zip=ZipFile.OpenRead(Path.Combine(tmp,"info.xlsx"))){
            foreach(var entry in zip.Entries){using var stream=entry.Open();XDocument.Load(stream);}
            using var stream2=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            var doc=XDocument.Load(stream2);
            Assert(doc.Descendants().Any(x=>x.Name.LocalName=="t"&&x.Value==s.Review),"xlsx roundtrip");
        }
    }
    using(var db=new Store(data)){
        state=db.Load();
        Assert(state.Seasons[0].Review==s.Review && state.History.Count==3 && state.Seasons[0].Episodes.SelectMany(e=>e.Files).Single(f=>f.Id==file.Id).Position==95,"restart");
        state.Seasons.Clear();db.Save(state);
        File.WriteAllText(Path.Combine(data,"images","1.jpg"),"wrong");
        Assert(db.Preview(backup).Contains("1 季"),"preview");
        state=db.Restore(backup);
        Assert(state.Seasons.Count==1&&state.Seasons[0].Manual&&state.Seasons[0].Draft=="草稿"&&File.ReadAllText(Path.Combine(data,"images","1.jpg"))=="img","restore");
        Assert(!state.Prefs.WatchFolders&&!state.Prefs.Resume&&state.Prefs.External==""&&state.Prefs.BackupFolder=="","restore resets computer-specific settings");
        var damage=Path.Combine(tmp,"damage.zip");
        File.Copy(backup,damage);
        using(var damaged=ZipFile.Open(damage,ZipArchiveMode.Update)){
            damaged.GetEntry("images/1.jpg")!.Delete();
            using var output=new StreamWriter(damaged.CreateEntry("images/1.jpg").Open());
            output.Write("corruption");
        }
        bool rejected=false;
        try{db.Restore(damage);}catch(InvalidDataException){rejected=true;}
        Assert(rejected&&db.Load().Seasons.Count==1,"damaged restore");
    }
    var renamed=Path.Combine(root,"retitled.mkv");
    File.Move(f1,renamed);
    await Scan(root);
    s=state.Seasons[0];file=s.Episodes.SelectMany(e=>e.Files).Single(f=>f.Id==file.Id);
    Assert(file.Path==renamed&&file.Position==95,"rename");
    var oldRoot=root;
    root=Path.Combine(tmp,"迁移");
    Directory.Move(oldRoot,root);
    LibraryScanner.MoveRoot(state,oldRoot,root);await Scan(root);
    Assert(file.Path==Path.Combine(root,"retitled.mkv")&&file.Position==95&&file.Problem=="","remap root");
    Watch.Rewatch(s);
    Assert(!s.Manual&&file.Position==0&&s.Round==2&&state.History.Count==3,"rewatch");
    LibraryScanner.Reassign(state,file,"真实名字",1,5,"正片",true);
    Sample("Star S02E06 [1080p].mkv","new6");
    await Scan(root);
    Assert(state.Seasons.Any(x=>x.Series=="真实名字"&&x.Episodes.Count==2),"folder binding");
    LibraryScanner.Detach(state,file);
    await Scan(root);
    Assert(!state.Seasons.SelectMany(x=>x.Episodes).SelectMany(x=>x.Files).Any(f=>f.Path==file.Path),"detach");
    await Scan(file.Path);
    Assert(state.Seasons.SelectMany(x=>x.Episodes).SelectMany(x=>x.Files).Any(f=>f.Path==file.Path),"explicit reimport");
    var manual=new LibraryState();
    LibraryScanner.Apply(manual,await LibraryScanner.ScanAsync(manual,[file.Path]));
    var manualFile=manual.Seasons.Single().Episodes.Single().Files.Single();
    manualFile.Position=123;
    var parked=Path.Combine(root,"temp.mkv");
    File.Move(manualFile.Path,parked);
    Assert(await LibraryScanner.RefreshFilesAsync(manual)==1&&manualFile.Problem=="本地视频文件不存在"&&manualFile.Position==123,"missing standalone file keeps history");
    File.Move(parked,manualFile.Path);
    Assert(await LibraryScanner.RefreshFilesAsync(manual)==1&&manualFile.Problem==""&&manualFile.Position==123,"standalone file returns");
    File.WriteAllText(manualFile.Path,"a different movie");
    Assert(await LibraryScanner.RefreshFilesAsync(manual)==1&&manualFile.Problem.Contains("重新导入")&&manualFile.Position==123,"standalone replacement is isolated");
    manual.Roots.Add(root);
    File.Delete(manualFile.Path);
    Assert(await LibraryScanner.RefreshFilesAsync(manual)==0,"watched roots handled by scan");
    manual.Prefs.WatchFolders=false;
    Assert(await LibraryScanner.RefreshFilesAsync(manual)==1&&manualFile.Problem=="本地视频文件不存在","unwatched roots have local status check");
    using var stop=new CancellationTokenSource();
    stop.Cancel();
    bool cancelled=false;
    try{await LibraryScanner.RefreshFilesAsync(manual,stop.Token);}catch(OperationCanceledException){cancelled=true;}
    Assert(cancelled&&manualFile.Problem=="本地视频文件不存在","cancelled availability check is non-destructive");
    // Check both path orders. A returning original wins over its copy, and a
    // replacement never inherits the progress of a cut renamed in the same scan.
    {
        static MediaFile[] Versions(LibraryState library)=>library.Seasons
            .SelectMany(x=>x.Episodes).SelectMany(x=>x.Files).ToArray();
        static async Task Rescan(LibraryState library,string dir)=>
            LibraryScanner.Apply(library,await LibraryScanner.ScanAsync(library,[dir]));

        foreach(var (scenario,missingFirst,replace,otherTitle) in new[]{
            ("returned-plus-copy",true,false,"Zeta"),
            ("rename-before-replacement",true,true,"Alpha"),
            ("rename-after-replacement",false,true,"Zeta")
        }){
            var dir=Directory.CreateDirectory(Path.Combine(tmp,scenario)).FullName;
            var original=Path.Combine(dir,"Mid S01E01.mkv");
            var other=Path.Combine(dir,otherTitle+" S01E01.mkv");
            var library=new LibraryState();
            File.WriteAllText(original,"original cut");
            await Rescan(library,dir);
            var series=library.Seasons.Single();
            var episode=series.Episodes.Single();
            var cut=episode.Files.Single();
            Watch.Update(library,series,episode,cut,new(),0,73,100,73);
            var savedId=cut.Id;
            var held=Path.Combine(dir,"held.tmp");
            File.Move(original,held);
            if(missingFirst)await Rescan(library,dir);
            File.Move(held,other);
            if(replace)File.WriteAllText(original,"different version");
            else File.Copy(other,original);
            await Rescan(library,dir);
            using var store=new Store(Path.Combine(dir,"db"));
            store.Save(library);
            var reloaded=store.Load();
            var versions=Versions(reloaded);
            Assert(versions.Length==2 && versions.Any(v=>v.Id==savedId && v.Position==73 &&
                v.Path==(replace?other:original) && v.Problem=="") &&
                reloaded.History.Single().FileId==savedId,scenario+" retains original identity and progress");
            Assert(versions.Any(v=>v.Id!=savedId && v.Path==(replace?original:other) &&
                v.Position==0 && (!replace||v.Pending)),scenario+" keeps the other cut separate");
        }

        var rangeDir=Directory.CreateDirectory(Path.Combine(tmp,"ranges")).FullName;
        var normal=Path.Combine(rangeDir,"Valid S01E03.mkv");
        var unusual=Path.Combine(rangeDir,"٠١-١٢.mkv");
        File.WriteAllText(normal,"normal");
        File.WriteAllText(unusual,"ambiguous");
        var ranges=new LibraryState();
        string? rangeFailure=null;
        try{await Rescan(ranges,rangeDir);}
        catch(FormatException ex){rangeFailure=ex.Message;}
        Assert(rangeFailure==null,"Unicode digits aborted import: "+rangeFailure);
        Assert(Versions(ranges).Any(v=>v.Path==normal&&!v.Pending) &&
            Versions(ranges).Any(v=>v.Path==unusual&&v.Pending),"ambiguous range does not block other imports");
    }
    {
        var pending=new Episode{Number=1,Files=[new(){Pending=true}]};
        var confirmed=new Episode{Number=2,Files=[new()]};
        var series=new Season{Total=2,Finished=true,Episodes=[pending,confirmed]};
        var library=new LibraryState{Seasons=[series]};
        foreach(var ep in series.Episodes)
            Watch.Update(library,series,ep,ep.Files[0],new(),0,91,100,91);
        Assert(confirmed.Watched&&series.Status!="看完","pending episode cannot complete a season");
        pending.Files[0].Pending=false;
        Watch.Update(library,series,pending,pending.Files[0],new(),0,91,100,91);
        Assert(series.Status=="看完","season can finish after confirmation");
    }

    // Restore tests include one shared filename, one incoming-only file, and
    // assets that belong solely to the previous library.
    {
        var incoming=Path.Combine(tmp,"incoming.zip");
        var sourceDir=Directory.CreateDirectory(Path.Combine(tmp,"source-library")).FullName;
        Directory.CreateDirectory(Path.Combine(sourceDir,"images"));
        File.WriteAllText(Path.Combine(sourceDir,"images","cover.png"),"new cover");
        File.WriteAllText(Path.Combine(sourceDir,"images","extra.png"),"new extra");
        using(var source=new Store(sourceDir)){
            source.Save(new(){Seasons=[new(){Name="Incoming",Cover="images/cover.png"}]});
            source.Backup(incoming);
        }
        var liveDir=Directory.CreateDirectory(Path.Combine(tmp,"live-library")).FullName;
        var images=Directory.CreateDirectory(Path.Combine(liveDir,"images")).FullName;
        var shots=Directory.CreateDirectory(Path.Combine(liveDir,"shots")).FullName;
        var snapshots=Directory.CreateDirectory(Path.Combine(liveDir,"backups")).FullName;
        var cover=Path.Combine(images,"cover.png");
        var extra=Path.Combine(images,"extra.png");
        var shot=Path.Combine(shots,"old.png");
        var playerSettings=Path.Combine(liveDir,"player.json");
        var notes=Path.Combine(shots,"notes.txt");
        File.WriteAllText(cover,"old cover");
        File.WriteAllText(shot,"private shot");
        File.WriteAllText(playerSettings,"{}");
        File.WriteAllText(notes,"unmanaged");
        using var live=new Store(liveDir);
        var prior=new Season{Name="Previous",Favorite=true,Cover="images/cover.png"};
        live.Save(new(){Seasons=[prior],Captures=[new(){SeasonId=prior.Id,Path="shots/old.png"}]});
        using(var connection=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(liveDir,"library.sqlite3"),Pooling=false}.ToString())){
            connection.Open();
            using var command=connection.CreateCommand();
            command.CommandText="CREATE TRIGGER fail_restore BEFORE INSERT ON records WHEN NEW.kind='season' BEGIN SELECT RAISE(ABORT,'restore interrupted'); END";
            command.ExecuteNonQuery();
            bool interrupted=false;
            try{live.Restore(incoming);}
            catch(SqliteException ex)when(ex.Message.Contains("restore interrupted")){interrupted=true;}
            Assert(interrupted,"restore reached the injected database failure");
            command.CommandText="DROP TRIGGER fail_restore";
            command.ExecuteNonQuery();
        }
        using(var observer=new Store(liveDir)){
            var old=observer.Load();
            Assert(old.Seasons.Single().Id==prior.Id && old.Captures.Count==1 &&
                File.ReadAllText(cover)=="old cover" && !File.Exists(extra) &&
                File.ReadAllText(shot)=="private shot" && File.ReadAllText(playerSettings)=="{}",
                "failed restore rolls back database, replaced assets, additions and removals");
        }
        var earlier=Directory.GetFiles(snapshots,"恢复前-*.zip");
        live.Restore(incoming);
        Assert(live.Load().Seasons.Single().Name=="Incoming" && File.ReadAllText(cover)=="new cover" &&
            File.ReadAllText(extra)=="new extra" && File.ReadAllText(notes)=="unmanaged",
            "restore retries successfully and leaves unrelated files alone");
        var fresh=Path.Combine(tmp,"restored-export.zip");
        live.Backup(fresh);
        using(var archive=ZipFile.OpenRead(fresh))
            Assert(!File.Exists(playerSettings) && archive.GetEntry("player.json")==null &&
                archive.GetEntry("shots/old.png")==null,"new backup excludes previous settings and screenshots");
        var snapshot=Directory.GetFiles(snapshots,"恢复前-*.zip").Except(earlier).Single();
        var undoDir=Path.Combine(tmp,"undo-library");
        using var undo=new Store(undoDir);
        var previous=undo.Restore(snapshot);
        Assert(previous.Seasons.Single().Id==prior.Id && previous.Seasons.Single().Favorite &&
            previous.Captures.Single().SeasonId==prior.Id &&
            File.ReadAllText(Path.Combine(undoDir,"images","cover.png"))=="old cover" &&
            File.ReadAllText(Path.Combine(undoDir,"shots","old.png"))=="private shot" &&
            File.ReadAllText(Path.Combine(undoDir,"player.json"))=="{}","pre-restore snapshot can recover all previous assets");
    }

    var benchmark=Enumerable.Range(1,1000).Select(i=>new Season{Series="混合番剧"+i,Name="第一季",Aliases=["Random title "+i]}).ToList();
    var clock=Stopwatch.StartNew();
    var results=benchmark.Count(x=>LibraryScanner.Matches(x,"hhfj"));
    Console.WriteLine($"First search 1000 synthetic rows: {clock.ElapsedMilliseconds} ms ({results} results)");
    clock.Restart();
    for(int i=0;i<20;i++)benchmark.Count(x=>LibraryScanner.Matches(x,"notfound"));
    Console.WriteLine($"Average warm search {clock.Elapsed.TotalMilliseconds/20:F2} ms");
    var perfRoot=Path.Combine(tmp,"checkpoints");
    var many=new LibraryState{Seasons=benchmark};
    foreach(var season in benchmark){
        for(int i=1;i<=12;i++)season.Episodes.Add(new Episode{Number=i,Files=[new(){Duration=1440,Position=42}]});
        var ep=season.Episodes[0];
        many.History.Add(new WatchSession{SeasonId=season.Id,EpisodeId=ep.Id,FileId=ep.Files[0].Id,Seconds=42,Position=42});
    }
    var target=benchmark[0];
    var video=target.Episodes[1].Files[0];
    var active=new WatchSession();
    using(var db=new Store(perfRoot)){
        db.Save(many);
        video.Position=8;
        benchmark[1].Review="unrelated pending edit";
        db.SavePlayback(target,active);
        using var read=new Store(perfRoot);
        var seek=read.Load();
        Assert(seek.Seasons[0].Episodes[1].Files[0].Position==8&&seek.History.Count==1000&&seek.Seasons[1].Review=="","seek checkpoint touches one season and no history");
        Watch.Update(many,target,target.Episodes[1],video,active,8,10,1440,2);
        db.SavePlayback(target,active);
        var firstCheckpoint=read.Load();
        Assert(firstCheckpoint.History.Last().Seconds==2&&firstCheckpoint.Seasons[0].Episodes[1].Files[0].Position==10,"new positive session persisted");
        db.Save(many);
        Assert(read.Load().Seasons[1].Review==benchmark[1].Review,"following full save persists unrelated pending edit");
        using var trigger=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(perfRoot,"library.sqlite3"),Pooling=false}.ToString());
        trigger.Open();
        using var cmd=trigger.CreateCommand();
        cmd.CommandText="CREATE TRIGGER fail_checkpoint BEFORE UPDATE ON records WHEN NEW.kind='session' BEGIN SELECT RAISE(ABORT,'test rollback'); END";
        cmd.ExecuteNonQuery();
        Watch.Update(many,target,target.Episodes[1],video,active,10,12,1440,2);
        bool aborted=false;
        try{db.SavePlayback(target,active);}catch(SqliteException){aborted=true;}
        var rolledBack=read.Load();
        Assert(aborted&&rolledBack.History.Last().Seconds==2&&rolledBack.Seasons[0].Episodes[1].Files[0].Position==10,"checkpoint transaction rollback");
        cmd.CommandText="DROP TRIGGER fail_checkpoint";cmd.ExecuteNonQuery();
        db.SavePlayback(target,active);
        var retry=read.Load();
        Assert(retry.History.Last().Seconds==4&&retry.Seasons[0].Episodes[1].Files[0].Position==12,"retry after rollback");
        cmd.CommandText="CREATE TRIGGER fail_edit BEFORE UPDATE ON records WHEN NEW.kind='season' BEGIN SELECT RAISE(ABORT,'edit interrupted'); END";
        cmd.ExecuteNonQuery();
        target.Rating=9;
        many.Prefs.Theme="深灰";
        benchmark[2].Review="reserved";
        aborted=false;
        try{db.SaveEdits(many,[target]);}catch(SqliteException){aborted=true;}
        var beforeEdit=read.Load();
        Assert(aborted && beforeEdit.Seasons[0].Rating==0 && beforeEdit.Prefs.Theme!="深灰","season and settings rollback together");
        cmd.CommandText="DROP TRIGGER fail_edit";cmd.ExecuteNonQuery();
        db.SaveEdits(many,[target]);
        var afterEdit=read.Load();
        Assert(afterEdit.Seasons[0].Rating==9 && afterEdit.Prefs.Theme=="深灰" && afterEdit.Seasons[2].Review=="" &&
            afterEdit.History.Last().Seconds==4,"retry scoped edits does not commit unrelated drafts or overwrite progress");
        Assert(db.CheckRecords()==(1000,1001,0,0),"read-only library health agrees with saved state");
        double TimeSave(bool full){
            Watch.Update(many,target,target.Episodes[1],video,active,video.Position,video.Position+5,1440,5);
            clock.Restart();
            if(full)db.Save(many);else db.SavePlayback(target,active);
            clock.Stop();
            return clock.Elapsed.TotalMilliseconds;
        }
        var totals=new List<double>();var checkpoints=new List<double>();
        for(int i=0;i<3;i++){totals.Add(TimeSave(true));checkpoints.Add(TimeSave(false));}
        Console.WriteLine($"SQLite 1000 synthetic seasons, 12000 files, 1001 sessions. Full ms: {string.Join(", ",totals.Select(v=>v.ToString("F2")))}. Playback ms: {string.Join(", ",checkpoints.Select(v=>v.ToString("F2")))}");
        var verified=read.Load();
        Assert(verified.Seasons[0].Episodes[1].Files[0].Position==42&&verified.History.Last().Seconds==34,"six committed saves");
        var transfer=Path.Combine(tmp,"progress.zip");
        db.Backup(transfer);
        many.History.Remove(active);
        many.Seasons.Remove(target);
        db.Save(many);
        db.SavePlayback(target,active);
        var removed=read.Load();
        Assert(removed.History.Count==1000&&removed.Seasons.Count==999,"deleted season not resurrected");
        many=db.Restore(transfer);
        var restoredSeason=many.Seasons.Single(x=>x.Id==target.Id);var restoredSession=many.History.Single(x=>x.Id==active.Id);
        var restoredFile=restoredSeason.Episodes[1].Files[0];
        Watch.Update(many,restoredSeason,restoredSeason.Episodes[1],restoredFile,restoredSession,42,47,1440,5);
        db.SavePlayback(restoredSeason,restoredSession);
    }
    using(var again=new Store(perfRoot)){
        var result=again.Load();
        Assert(result.Seasons.Single(x=>x.Id==target.Id).Episodes[1].Files[0].Position==47&&result.History.Single(x=>x.Id==active.Id).Seconds==39,"restore checkpoint restart");
    }
}finally{Directory.Delete(tmp,true);}
Console.WriteLine($"{tests-failed}/{tests} passed");
return failed==0?0:1;
