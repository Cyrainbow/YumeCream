using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnimeDesk;

internal static class GalleryRotationChecks
{
    internal static async Task Run(string parent,Action<bool,string> check)
    {
        byte[] good=Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        string folder=Directory.CreateDirectory(Path.Combine(parent,"rotation")).FullName;
        string profile=Path.Combine(folder,"profile");
        string image=Path.Combine(profile,"shots","one.png");
        using var store=new Store(profile);
        store.Save(new(){Captures=[new(){Path="shots/one.png",Favorite=true}]});
        WriteFixture(image,good);
        var patterns=Path.Combine(folder,"patterns");
        await store.BackupBeforeChangeAsync(patterns,true);
        await store.BackupBeforeChangeAsync(patterns,false);
        string Prefix(bool auto)
        {
            var sample=Path.GetFileName(Directory.GetFiles(patterns,auto?"修改前-自动-*":"修改前-操作-*").Single());
            return string.Join('-',sample.Split('-').Take(3))+"-";
        }
        string automatic=Prefix(true),manual=Prefix(false);
        string[] Queue(string dir,string prefix)=>Directory.GetFiles(dir,prefix+"*.zip").Order(StringComparer.Ordinal).ToArray();

        // All source files are immutable. Only change the isolated registration,
        // or prepare a different archive in memory before publishing it once.
        static void WriteFixture(string path,byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            output.Write(bytes);
        }
        static void ZipFixture(string source,string path,Action<ZipArchive> edit)
        {
            using var buffer=new MemoryStream();
            buffer.Write(File.ReadAllBytes(source));
            buffer.Position=0;
            using(var zip=new ZipArchive(buffer,ZipArchiveMode.Update,true))edit(zip);
            WriteFixture(path,buffer.ToArray());
        }
        void SelectPicture(bool healthy)
        {
            var state=store.Load();
            var capture=state.Captures.Single();
            string relative=healthy?"shots/one.png":"shots/empty.png";
            if(capture.Path==relative)return;
            capture.Path=relative;
            store.Save(state);
        }

        // Keep the archive's real database, file hashes and managed filename.
        // Older writers had no damage marker even for a zero-length image.
        string Legacy(string dir,string prefix,int day,bool healthy,bool wrongDigest=false)
        {
            string name=prefix+$"202001{day:D2}-010101-0000000-"+Guid.NewGuid().ToString("N")+".zip";
            string path=Path.Combine(dir,name);
            SelectPicture(healthy);
            string original=Path.Combine(patterns,name);
            store.Backup(original,false);
            ZipFixture(original,path,zip=>{
                var entry=zip.GetEntry("manifest.json")!;
                JsonNode manifest;
                using(var input=entry.Open())manifest=JsonNode.Parse(input)!;
                manifest["ManagedSnapshot"]=name;
                manifest.AsObject().Remove("DamagedPictures");
                if(wrongDigest)manifest["Files"]!["shots/one.png"]=new string('F',64);
                entry.Delete();
                using var output=zip.CreateEntry("manifest.json").Open();
                JsonSerializer.Serialize(output,manifest);
            });
            return path;
        }
        async Task<string> Add(string dir,bool auto,bool healthy)
        {
            SelectPicture(healthy);
            var prefix=auto?automatic:manual;
            var previous=Queue(dir,prefix);
            await store.BackupBeforeChangeAsync(dir,auto);
            return Queue(dir,prefix).Except(previous).Single();
        }
        foreach(bool auto in new[]{true,false})
            foreach(int broken in new[]{1,2})await ChangedAfterWrite(auto,broken);

        async Task ChangedAfterWrite(bool auto,int broken)
        {
            int limit=auto?3:5;
            string dir=Directory.CreateDirectory(Path.Combine(folder,$"edited-{auto}-{broken}")).FullName;
            string staging=Directory.CreateDirectory(Path.Combine(dir,"source")).FullName;
            var history=new WatchSession();
            var state=store.Load();
            state.History=[history];
            var archives=new List<string>();
            var changed=new Dictionary<string,byte[]>();
            async Task Snapshot(bool staged=false)
            {
                history.Seconds=archives.Count+1;
                store.Save(state);
                if(!staged){
                    archives.Add(await Add(dir,auto,true));
                    return;
                }
                var original=await Add(staging,auto,true);
                var path=Path.Combine(dir,Path.GetFileName(original));
                var bytes=File.ReadAllBytes(original);
                if(archives.Count>=1&&archives.Count<=broken){
                    int offset=bytes.AsSpan().IndexOf(good);
                    if(offset<0)throw new Exception("Expected a stored PNG");
                    bytes[offset+45]^=1;
                    changed[path]=bytes;
                }
                WriteFixture(path,bytes);
                archives.Add(path);
            }
            for(int i=0;i<limit;i++)await Snapshot(staged:true);
            var first=File.ReadAllBytes(archives[0]);
            foreach(var path in changed.Keys){
                using var zip=ZipFile.OpenRead(path);
                using var input=zip.GetEntry("manifest.json")!.Open();
                var manifest=JsonNode.Parse(input)!;
                check(manifest["ManagedSnapshot"]!.GetValue<string>()==Path.GetFileName(path)&&
                    manifest["DamagedPictures"]!.AsArray().Count==0,
                    "write-time marker still reports no damage");
                try{store.Preview(path);check(false,"post-write damage accepted by preview");}
                catch(Exception e)when(e is InvalidDataException or IOException){check(true,"post-write damage detected");}
            }
            string label=$"automatic={auto} broken={broken}";
            for(int i=0;i<broken;i++){
                await Snapshot();
                check(File.Exists(archives[0])&&File.ReadAllBytes(archives[0]).SequenceEqual(first),
                    "last good archive protected "+label);
            }
            using(var target=new Store(Path.Combine(dir,"test-restore"))){
                if(File.Exists(archives[0]))
                    check(target.Restore(archives[0]).History.Single().Seconds==1,"oldest history recoverable "+label);
                check(target.Restore(archives[^1]).History.Single().Seconds==archives.Count,"latest history recoverable "+label);
            }
            await Snapshot();
            check(!File.Exists(archives[0])&&archives.Skip(1).All(File.Exists),"retire only with enough replacements "+label);
            await Snapshot();
            check(changed.All(x=>File.Exists(x.Key)&&File.ReadAllBytes(x.Key).SequenceEqual(x.Value)),
                "unknown archives are retained unchanged "+label);
            check(Queue(dir,auto?automatic:manual).Length==limit+broken,"only healthy backups fill quota "+label);
            check(Directory.GetFiles(staging,"*.zip").Length==limit&&changed.Keys.All(path=>
                !store.Preview(Path.Combine(staging,Path.GetFileName(path))).Contains("损坏")),
                "original archives still verify "+label);
            if(broken!=1)return;
            // Use another queue containing intact snapshots from the same profile.
            // Being temporarily unreadable must not itself count as evidence.
            string prefix=auto?automatic:manual;
            string guarded=Directory.CreateDirectory(Path.Combine(dir,"locked")).FullName;
            foreach(var path in Queue(staging,prefix))
                WriteFixture(Path.Combine(guarded,Path.GetFileName(path)),File.ReadAllBytes(path));
            var protectedSet=Queue(guarded,prefix);
            using(var held=File.Open(protectedSet[1],FileMode.Open,FileAccess.Read,FileShare.None))
                await Add(guarded,auto,true);
            check(protectedSet.All(File.Exists)&&Queue(guarded,prefix).Length==limit+1,
                "locked snapshot neither displaced nor counted "+label);
            using var cancel=new CancellationTokenSource();
            cancel.Cancel();
            try{await store.BackupBeforeChangeAsync(guarded,auto,cancel.Token);check(false,"cancel expected "+label);}
            catch(OperationCanceledException){
                check(protectedSet.All(File.Exists)&&Queue(guarded,prefix).Length==limit+1,
                    "cancelled snapshot leaves queue untouched "+label);
            }
            await Add(guarded,auto,true);
            check(Queue(guarded,prefix).Length==limit&&!File.Exists(protectedSet[0])&&!File.Exists(protectedSet[1]),
                "healthy rotation resumes after unlocking "+label);
        }

        // Force the byte budget independently of the count, without multi-GB fixtures.
        string small=Directory.CreateDirectory(Path.Combine(folder,"budget")).FullName;
        var oldest=await Add(small,true,true);
        var middle=await Add(small,true,true);
        var newest=await Add(small,true,true);
        long budget=new FileInfo(newest).Length+new FileInfo(middle).Length;
        using(var stop=new CancellationTokenSource()){
            using var reader=new Store(profile,decodePicture:_=>stop.Cancel());
            try{
                reader.RotateSnapshots(small,automatic,Path.GetFileName(newest),3,budget,Store.SnapshotHealth.Complete,stop.Token);
                check(false,"cancellation during retained image verification");
            }catch(OperationCanceledException){
                check(Queue(small,automatic).Length==3,"cancellation protects all recovery points");
            }
        }
        store.RotateSnapshots(small,automatic,Path.GetFileName(newest),3,budget,Store.SnapshotHealth.Complete,default);
        check(!File.Exists(oldest)&&File.Exists(middle)&&File.Exists(newest),"byte limit retains exactly the two newest verified archives");

        WriteFixture(Path.Combine(profile,"shots","empty.png"),[]);
        var mixed=Path.Combine(folder,"mixed");
        var a=Legacy(mixed,automatic,1,true);
        var b=Legacy(mixed,automatic,2,false);
        var c=Legacy(mixed,automatic,3,false);
        check(!store.Preview(a).Contains("损坏")&&store.Preview(b).Contains("1 张损坏")&&
            store.Preview(c).Contains("1 张损坏"),"legacy fixtures have readable data and consistent checksums");
        byte[] legacyFirst=File.ReadAllBytes(a);
        var user=Legacy(mixed,manual,1,true);
        for(int day=2;day<=5;day++)Legacy(mixed,manual,day,false);
        var d=await Add(mixed,true,true);
        check(Queue(mixed,automatic).SequenceEqual([a,c,d])&&!File.Exists(b)&&File.ReadAllBytes(a).SequenceEqual(legacyFirst),
            "old A and new D are healthy, evict B before either one");
        check(Queue(mixed,manual).Length==5&&File.Exists(user),"automatic snapshots leave the manual queue untouched");
        var userNew=await Add(mixed,false,true);
        check(Queue(mixed,manual).Length==5&&File.Exists(user)&&File.Exists(userNew),
            "manual queue keeps both healthy snapshots");
        check(Queue(mixed,automatic).SequenceEqual([a,c,d]),"manual rotation leaves automatic queue untouched");
        for(int i=0;i<4;i++)await Add(mixed,true,false);
        check(File.Exists(a)&&File.Exists(d)&&Queue(mixed,automatic).Length==5,"incomplete writes only rotate incomplete snapshots");
        var e=await Add(mixed,true,true);
        check(Queue(mixed,automatic).SequenceEqual([a,d,e]),"healthy recovery points win after repair");
        var f=await Add(mixed,true,true);
        check(Queue(mixed,automatic).SequenceEqual([d,e,f]),"healthy old snapshot retires after enough healthy replacements");

        // A checked snapshot's manifest alone cannot vouch for a missing
        // ZIP entry. A later rotation must leave such an archive untouched.
        var missing=Directory.CreateDirectory(Path.Combine(folder,"changed")).FullName;
        var healthyOld=await Add(missing,true,true);
        var intact=await Add(Directory.CreateDirectory(Path.Combine(missing,"source")).FullName,true,true);
        var altered=Path.Combine(missing,Path.GetFileName(intact));
        ZipFixture(intact,altered,zip=>zip.GetEntry("shots/one.png")!.Delete());
        byte[] damagedArchive=File.ReadAllBytes(altered);
        for(int i=0;i<2;i++)await Add(missing,true,true);
        check(File.Exists(healthyOld),"archive with missing entry cannot displace a healthy snapshot");
        await Add(missing,true,true);
        check(File.Exists(altered)&&File.ReadAllBytes(altered).SequenceEqual(damagedArchive),
            "archive with a missing entry is never automatically deleted");

        var guarded=Path.Combine(folder,"guarded");
        var earlier=Legacy(guarded,automatic,1,true);
        var wrong=Legacy(guarded,automatic,2,true,wrongDigest:true);
        var locked=Legacy(guarded,automatic,3,true);
        var foreign=locked[..^36]+Guid.NewGuid().ToString("N")+".zip";
        File.Copy(earlier,foreign);
        var recent=Legacy(guarded,automatic,4,true);
        byte[] invalid=File.ReadAllBytes(wrong),unrelated=File.ReadAllBytes(foreign);
        using(var hold=File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None))
            await Add(guarded,true,true);
        check(File.Exists(earlier)&&File.Exists(recent),"unverified archives cannot displace healthy recovery points");
        await Add(guarded,true,true);
        check(File.Exists(wrong)&&File.ReadAllBytes(wrong).SequenceEqual(invalid)&&
            File.ReadAllBytes(foreign).SequenceEqual(unrelated),"checksum failure and mismatched managed name stay untouched");
    }
}
