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
        Directory.CreateDirectory(Path.GetDirectoryName(image)!);
        using var store=new Store(profile);
        store.Save(new(){Captures=[new(){Path="shots/one.png",Favorite=true}]});
        File.WriteAllBytes(image,good);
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

        // Keep the archive's real database, file hashes and managed filename.
        // Older writers had no damage marker even for a zero-length image.
        string Legacy(string dir,string prefix,int day,bool healthy,bool wrongDigest=false)
        {
            string name=prefix+$"202001{day:D2}-010101-0000000-"+Guid.NewGuid().ToString("N")+".zip";
            string path=Path.Combine(dir,name);
            File.WriteAllBytes(image,healthy?good:[]);
            store.Backup(path,false);
            using var zip=ZipFile.Open(path,ZipArchiveMode.Update);
            var entry=zip.GetEntry("manifest.json")!;
            JsonNode manifest;
            using(var input=entry.Open())manifest=JsonNode.Parse(input)!;
            manifest["ManagedSnapshot"]=name;
            manifest.AsObject().Remove("DamagedPictures");
            if(wrongDigest)manifest["Files"]!["shots/one.png"]=new string('F',64);
            entry.Delete();
            using var output=zip.CreateEntry("manifest.json").Open();
            JsonSerializer.Serialize(output,manifest);
            return path;
        }
        async Task<string> Add(string dir,bool auto,bool healthy)
        {
            File.WriteAllBytes(image,healthy?good:[]);
            var prefix=auto?automatic:manual;
            var previous=Queue(dir,prefix);
            await store.BackupBeforeChangeAsync(dir,auto);
            return Queue(dir,prefix).Except(previous).Single();
        }
        var mixed=Path.Combine(folder,"mixed");
        var a=Legacy(mixed,automatic,1,true);
        var b=Legacy(mixed,automatic,2,false);
        var c=Legacy(mixed,automatic,3,false);
        check(!store.Preview(a).Contains("损坏")&&store.Preview(b).Contains("1 张损坏")&&
            store.Preview(c).Contains("1 张损坏"),"legacy fixtures have readable data and consistent checksums");
        byte[] first=File.ReadAllBytes(a);
        var user=Legacy(mixed,manual,1,true);
        for(int day=2;day<=5;day++)Legacy(mixed,manual,day,false);
        var d=await Add(mixed,true,true);
        check(Queue(mixed,automatic).SequenceEqual([a,c,d])&&!File.Exists(b)&&File.ReadAllBytes(a).SequenceEqual(first),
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
        var changed=Directory.CreateDirectory(Path.Combine(folder,"changed")).FullName;
        var healthyOld=await Add(changed,true,true);
        var altered=await Add(changed,true,true);
        using(var zip=ZipFile.Open(altered,ZipArchiveMode.Update))
            zip.GetEntry("shots/one.png")!.Delete();
        byte[] damagedArchive=File.ReadAllBytes(altered);
        for(int i=0;i<2;i++)await Add(changed,true,true);
        check(File.Exists(healthyOld),"archive with missing entry cannot displace a healthy snapshot");
        await Add(changed,true,true);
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
