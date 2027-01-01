using Microsoft.Data.Sqlite;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnimeDesk;

public sealed partial class Store
{
    static partial void ResetRestoredNetwork(Settings settings);
    readonly object archiveSync=new();
    const string ManifestName="manifest.json";
    const string RestoreJournalName=".restore-pending.json";
    const int ArchiveEntryLimit=100000;
    const long ManifestByteLimit=16L<<20;
    const long ArchiveByteLimit=100L<<30;
    const long JournalByteLimit=64L<<20;
    static readonly StringComparer FileComparer=StringComparer.OrdinalIgnoreCase;
    static readonly string[] AssetDirs=["images","shots","cache"];
    static readonly JsonSerializerOptions StrictJson=new(){AllowDuplicateProperties=false};
    sealed record Manifest(int Version,DateTime CreatedUtc,Dictionary<string,string> Files,bool BeforeExtras=false,
        string? ManagedSnapshot=null,string? GalleryBucket=null,string[]? MissingPictures=null,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]bool BeforeRestore=false,
        [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]string[]? DamagedPictures=null);
    sealed record RestoreJournal(string Id,string[] Previous,string[] Incoming,string[] NewDirectories);
    sealed class WorkDirectory : IDisposable
    {
        public string Name {get;}
        public WorkDirectory(string root,string? name=null)
        {
            Name=Path.Combine(root,name??(".stage-"+Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(Name);
        }
        public bool Keep {get;set;}
        public void Dispose(){if(!Keep)TryDeleteWorkDirectory(Name);}
    }
    static void TryDeleteWorkDirectory(string folder)
    {
        try{
            if(Attributes(folder) is { } attrs&&(attrs&(FileAttributes.Directory|FileAttributes.ReparsePoint))==FileAttributes.Directory)
                Directory.Delete(folder,true);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static bool Asset(string name)
    {
        if(name=="player.json")return true;
        var parts=name.Split('/');
        if(parts.Length<2||!AssetDirs.Contains(parts[0],FileComparer))return false;
        if(!parts.All(GalleryPaths.ValidPart))return false;
        return Path.GetExtension(name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" or ".avif" or ".img";
    }
    static IEnumerable<(string name,string full)> Assets(string root)
    {
        var player=Path.Combine(root,"player.json");
        if(File.Exists(player)&&!File.GetAttributes(player).HasFlag(FileAttributes.ReparsePoint))yield return ("player.json",player);
        foreach(string bucket in AssetDirs){
            string folder=Path.Combine(root,bucket);
            if(!Directory.Exists(folder)||File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))continue;
            var options=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint};
            foreach(var file in Directory.EnumerateFiles(folder,"*",options)){
                var name=Path.GetRelativePath(root,file).Replace('\\','/');
                if(Asset(name))yield return (name,file);
            }
        }
    }
    static string Copy(Stream input,Stream output,long length,byte[] buffer,CancellationToken cancellation=default,
        GalleryImageProbe? probe=null)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total=0;
        int read;
        while((read=input.Read(buffer,0,buffer.Length))>0){
            cancellation.ThrowIfCancellationRequested();
            if((total+=read)>length)throw new InvalidDataException("备份文件超过预期大小。");
            probe?.Append(buffer.AsSpan(0,read));
            hash.AppendData(buffer,0,read);output.Write(buffer,0,read);
        }
        if(total!=length)throw new InvalidDataException("备份文件长度与声明不一致。");
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // Older backups may contain other asset types. Do not infer damage for
    // unknown formats or unregistered artwork in the same directory.
    static GalleryImageProbe? Probe(string name,long length)=>
        name.StartsWith("shots/",StringComparison.OrdinalIgnoreCase)&&
        Path.GetExtension(name).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp"?new(name,length):null;

    static long EntryByteLimit(string name)=>name==DbName?4L<<30:256L<<20;

    public void Backup(string path)=>Backup(path,false);

    internal bool Backup(string path,bool beforeExtras)
    {
        lock(archiveSync){
            lock(sync)RecoverRestore();
            return BackupCore(path,beforeExtras).Health==SnapshotHealth.Complete;
        }
    }

    // A custom folder is never enumerated. Read only the paths recorded by this
    // exact database snapshot, not mutable UI rows or a newer live transaction.
    static string PackedPicture(string bucket,Capture row)
    {
        string key=(row.StorageRoot+"|"+row.Path).Replace('/','\\').ToUpperInvariant();
        string name=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
        return bucket+name+Path.GetExtension(row.Path).ToLowerInvariant();
    }

    static string? LocalPicture(Capture row)
    {
        var name=row.Path.Replace('\\','/');
        return name.StartsWith("shots/",StringComparison.OrdinalIgnoreCase)&&Asset(name)?name:null;
    }

    static string? MigrationPath(GalleryMigration? copy)
    {
        if(copy is not {CaptureId.Length:>0,Path.Length:>0,Sha256.Length:64})return null;
        var name=copy.Path.Replace('\\','/');
        return name.StartsWith("shots/",StringComparison.OrdinalIgnoreCase)&&Asset(name)?name:null;
    }

    // This index can only exclude an already enumerated local file. Never
    // follow a path supplied by a migration receipt, or match on bytes alone.
    Dictionary<string,string> RetainedPictures(SqliteConnection snapshot)
    {
        var receipts=new Dictionary<string,string>(FileComparer);
        if(Execute(snapshot,"SELECT payload FROM records WHERE kind='library' AND id='main'") is not string header)
            return receipts;
        var data=ReadHeader(header);
        foreach(var copy in data.Gallery.RetainedCopies)
            if(MigrationPath(copy) is {} name)receipts[name]=copy.Sha256;
        if(receipts.Count==0)return receipts;
        // Older releases could use a screenshot directly as artwork. These
        // references remain live even after the gallery itself moves away.
        void Keep(string? path){if(GalleryPaths.ArtworkName(root,path) is {} name)receipts.Remove(name);}
        Keep(data.Prefs.HeroImage);
        using var cmd=snapshot.CreateCommand();
        cmd.CommandText="SELECT json_extract(payload,'$.Cover'),json_extract(payload,'$.Background') FROM records WHERE kind='season'";
        using var reader=cmd.ExecuteReader();
        while(reader.Read()){
            Keep(reader[0] as string);
            Keep(reader[1] as string);
        }
        return receipts;
    }

    List<(string name,string full)> GalleryPictures(SqliteConnection snapshot,string bucket,
        HashSet<string> expected,CancellationToken cancellation,out int unknown)
    {
        unknown=0;
        var files=new List<(string,string)>();
        using var cmd=snapshot.CreateCommand();
        cmd.CommandText="SELECT payload FROM records WHERE kind='capture'";
        using var reader=cmd.ExecuteReader();
        while(reader.Read()){
            cancellation.ThrowIfCancellationRequested();
            var row=Parse<Capture>(reader.GetString(0));
            if(row.StorageRoot==""){
                // Local assets are already enumerated by Assets. Check them
                // against the actual ZIP entries, without a second disk walk.
                if(LocalPicture(row) is {} local)expected.Add(local);
                else unknown++;
                continue;
            }
            var name=PackedPicture(bucket,row);
            if(!expected.Add(name))continue;
            string? full=GalleryPaths.Disconnected(row.StorageRoot)?null:GalleryPaths.Resolve(root,row.StorageRoot,row.Path);
            if(File.Exists(full))files.Add((name,full));
        }
        return files;
    }

    static SnapshotHealth Health(int missing,int damaged,int unknown)=>
        unknown!=0?SnapshotHealth.Unverified:missing+damaged!=0?SnapshotHealth.Incomplete:SnapshotHealth.Complete;

    // Only the Windows host supplies the gallery decoder. A codec rejection
    // means damaged bytes. A read failure does not prove permanent damage.
    SnapshotHealth CheckPicture(Stream source)
    {
        if(decodePicture==null)return SnapshotHealth.Complete;
        try{
            source.Position=0;
            decodePicture(source);
            return SnapshotHealth.Complete;
        }catch(Exception e)when(e is InvalidDataException or FormatException or NotSupportedException){
            return SnapshotHealth.Incomplete;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException
            or ArgumentException or InvalidOperationException){
            return SnapshotHealth.Unverified;
        }
    }

    (string Bucket,SnapshotHealth Health) BackupCore(string path,bool beforeExtras=false,string? managedSnapshot=null,
        CancellationToken cancellation=default,bool daily=false,bool beforeRestore=false,byte[]? repairDaily=null)
    {
        string dest=Path.GetFullPath(path);
        if(!Path.GetExtension(dest).Equals(".zip",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 .zip 备份文件。");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        bool replace=managedSnapshot==null&&File.Exists(dest);
        if(replace&&File.GetAttributes(dest).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("备份位置包含链接，请另选文件名。");
        using var original=replace?File.OpenRead(dest):null;
        int unknown;
        string tmp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
        using var stage=new WorkDirectory(root);
        string snapshot=Path.Combine(stage.Name,DbName);
        string bucket="shots/"+Guid.NewGuid().ToString("N")+"/";
        var missing=new HashSet<string>(FileComparer);
        var damaged=new HashSet<string>(FileComparer);
        List<(string name,string full)> pictures;
        Dictionary<string,string>? retained;
        using(var target=Open(snapshot,SqliteOpenMode.ReadWriteCreate)){
            lock(sync)db.BackupDatabase(target);
            Execute(target,"PRAGMA journal_mode=DELETE;");
            CheckIntegrity(target);
            pictures=GalleryPictures(target,bucket,missing,cancellation,out unknown);
            retained=beforeRestore?null:RetainedPictures(target);
        }
        try{
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                using(var zip=new ZipArchive(output,ZipArchiveMode.Create,leaveOpen:true)){
                    var files=new Dictionary<string,string>(FileComparer);
                    var buffer=new byte[65536];
                    long remaining=ArchiveByteLimit;
                    foreach(var item in Assets(root).Prepend((name:DbName,full:snapshot)).Concat(pictures)){
                        cancellation.ThrowIfCancellationRequested();
                        using var source=File.OpenRead(item.full);
                        if(source.Length>EntryByteLimit(item.name))throw new InvalidDataException("备份项目过大。");
                        if(retained!=null&&!missing.Contains(item.name)&&retained.TryGetValue(item.name,out var digest)){
                            if(Copy(source,Stream.Null,source.Length,buffer,cancellation)==digest)continue;
                            source.Position=0;
                        }
                        if(files.Count>=ArchiveEntryLimit-1||(remaining-=source.Length)<0)
                            throw new InvalidDataException("资料超过当前备份格式的大小或数量限制。");
                        using var copy=zip.CreateEntry(item.name,item.name==DbName?CompressionLevel.Fastest:CompressionLevel.NoCompression).Open();
                        bool registered=missing.Contains(item.name);
                        var probe=registered?Probe(item.name,source.Length):null;
                        files.Add(item.name,Copy(source,copy,source.Length,buffer,cancellation,probe));
                        if(!registered)continue;
                        var result=probe is {Complete:false}?SnapshotHealth.Incomplete:CheckPicture(source);
                        if(result==SnapshotHealth.Incomplete)damaged.Add(item.name);
                        if(result==SnapshotHealth.Unverified)unknown++;
                    }
                    missing.ExceptWith(files.Keys);
                    if((daily||replace)&&Health(missing.Count,damaged.Count,unknown)!=SnapshotHealth.Complete)
                        throw new IOException("图库有失联、损坏或无法核验的图片，未替换已有备份。请检查原图，或另选新文件名保留现有资料。");
                    var bytes=JsonSerializer.SerializeToUtf8Bytes(new Manifest(Version,DateTime.UtcNow,files,beforeExtras,
                        managedSnapshot,pictures.Count==0&&missing.Count==0?null:bucket,missing.Count==0?null:missing.ToArray(),beforeRestore,
                        // An explicit empty list distinguishes a checked rollback
                        // snapshot from an older writer that never examined images.
                        unknown>0||damaged.Count==0&&(managedSnapshot==null||daily)?null:damaged.ToArray()));
                    if(bytes.LongLength>ManifestByteLimit)throw new InvalidDataException("备份清单超过大小限制。");
                    using var manifest=zip.CreateEntry(ManifestName).Open();
                    manifest.Write(bytes);
                }
                output.Flush(flushToDisk:true);
            }
            cancellation.ThrowIfCancellationRequested();
            var health=Health(missing.Count,damaged.Count,unknown);
            // A replacement must be recoverable from its published bytes,
            // not just from the files we intended to include.
            if((replace||repairDaily!=null)&&VerifyArchive(tmp,managedSnapshot,cancellation)!=SnapshotHealth.Complete)
                throw new IOException("新备份未通过恢复检查，已保留原有备份。");
            if(repairDaily!=null)PublishDailyRepair(tmp,dest,repairDaily);
            else if(original!=null){
                original.Dispose();
                File.Replace(tmp,dest,null);
            }else File.Move(tmp,dest);
            return (bucket,health);
        }finally{
            try{if(File.Exists(tmp))File.Delete(tmp);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        }
    }

    string ProfileKey()=>Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..16];

    // Each profile owns two independent rollback queues. A background refresh
    // must never evict the recovery point for a user's last destructive edit.
    public Task BackupBeforeChangeAsync(string folder,bool automatic,CancellationToken cancellation=default)
        => Task.Run(()=>{
            lock(archiveSync){
                cancellation.ThrowIfCancellationRequested();
                lock(sync)RecoverRestore();
                var prefix="修改前-"+(automatic?"自动":"操作")+"-"+ProfileKey()+"-";
                var name=prefix+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fffffff",System.Globalization.CultureInfo.InvariantCulture)
                    +"-"+Guid.NewGuid().ToString("N")+".zip";
                var dest=Path.Combine(folder,name);
                var snapshot=BackupCore(dest,managedSnapshot:name,cancellation:cancellation);
                // Rotation is best effort and only ever follows a successful atomic commit.
                try{
                    if(snapshot.Health!=SnapshotHealth.Unverified)
                        RotateSnapshots(folder,prefix,name,automatic?3:5,automatic?2L<<30:4L<<30,snapshot.Health,cancellation);
                }catch(OperationCanceledException)when(cancellation.IsCancellationRequested){}
                catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
            }
        },cancellation);

#if LIBRARY_CHECKS
    internal
#endif
    enum SnapshotHealth { Unverified, Incomplete, Complete }

    // Keep all evidence for a rotation open without write/delete sharing
    // until the decision is complete. File names or prior health flags alone
    // never entitle a snapshot to consume a slot or to be removed.
    sealed class Rotation(Store owner,CancellationToken cancellation=default) : IDisposable
    {
        readonly Dictionary<string,FileStream> held=new(FileComparer);
        readonly HashSet<string> decoded=new(StringComparer.Ordinal);

        internal SnapshotHealth Check(string path)
        {
            cancellation.ThrowIfCancellationRequested();
            try{
                if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return SnapshotHealth.Unverified;
                var file=File.OpenRead(path);
                try{
                    var health=owner.VerifyArchive(path,Path.GetFileName(path),cancellation,decoded);
                    if(health==SnapshotHealth.Unverified)file.Dispose();
                    else held.Add(path,file);
                    return health;
                }catch{file.Dispose();throw;}
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
                return SnapshotHealth.Unverified;
            }
        }
        internal long Size(string path)=>held[path].Length;

        internal void Retire(string path)
        {
            cancellation.ThrowIfCancellationRequested();
            if(!held.Remove(path,out var file))return;
            try{
                using(file){
                    var candidate=new FileInfo(path);
                    if(!candidate.Exists||candidate.Attributes.HasFlag(FileAttributes.ReparsePoint)||
                        candidate.Length!=file.Length||candidate.LastWriteTimeUtc!=File.GetLastWriteTimeUtc(file.SafeFileHandle))return;
                }
                File.Delete(path);
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
        }
        public void Dispose(){foreach(var file in held.Values)file.Dispose();}
    }

#if LIBRARY_CHECKS
    internal
#endif
    void RotateSnapshots(string folder,string prefix,string newest,int limit,long bytes,SnapshotHealth written,CancellationToken cancellation)
    {
        var current=new FileInfo(Path.Combine(folder,newest));
        var older=new DirectoryInfo(folder).EnumerateFiles(prefix+"*.zip")
            .Where(f=>!FileComparer.Equals(f.Name,newest)&&f.Name.StartsWith(prefix,StringComparison.Ordinal))
            .OrderByDescending(f=>f.Name,StringComparer.Ordinal).ToArray();
        if(older.Length<limit&&older.Sum(f=>f.Length)<=bytes-current.Length)return;
        using var rotation=new Rotation(this,cancellation);
        if(written==SnapshotHealth.Unverified||rotation.Check(current.FullName)!=written)return;
        bytes-=rotation.Size(current.FullName);
        int kept=1;
        var candidates=older.Select(f=>(Path:f.FullName,Health:rotation.Check(f.FullName)))
            .Where(x=>x.Health==SnapshotHealth.Incomplete||written==SnapshotHealth.Complete&&x.Health==SnapshotHealth.Complete)
            .OrderByDescending(x=>x.Health==SnapshotHealth.Complete);
        foreach(var item in candidates){
            long length=rotation.Size(item.Path);
            if(kept<limit&&length<=bytes){kept++;bytes-=length;}
            else rotation.Retire(item.Path);
        }
    }
    static Manifest? ManagedManifest(FileInfo file)
    {
        file.Refresh();
        if((file.Attributes&FileAttributes.ReparsePoint)!=0)return null;
        using var zip=ZipFile.OpenRead(file.FullName);
        if(zip.GetEntry(DbName)==null||zip.GetEntry(ManifestName) is not {Length: >= 0 and <= ManifestByteLimit} entry)return null;
        var m=ReadManifest(entry);
        if(m?.Version!=Version||m.ManagedSnapshot!=file.Name||m.Files?.ContainsKey(DbName)!=true)return null;
        // Cross-check the ZIP directory even for snapshots with an explicit
        // health marker. A missing entry invalidates that marker.
        if(m.Files.Count+1!=zip.Entries.Count||m.Files.Keys.Any(name=>zip.GetEntry(name)==null))return null;
        return m;
    }
    static void CheckIntegrity(SqliteConnection source)
    {
        if(Convert.ToInt32(Execute(source,"PRAGMA user_version;"))!=Version)
            throw new InvalidDataException("备份数据库版本与当前应用不一致。");
        if(Execute(source,"PRAGMA integrity_check;") as string!="ok")
            throw new InvalidDataException("备份未通过完整性检查。");
    }
    public void AutoBackup(string? folder=null)
    {
        if(string.IsNullOrWhiteSpace(folder))folder=Path.Combine(root,"backups");
        var today=DateTime.Today;
        var prefix="YumeCream-auto-"+ProfileKey()+"-";
        var name=prefix+FormattableString.Invariant($"{today:yyyy-MM-dd}.zip");
        var file=Path.Combine(folder,name);
        lock(archiveSync){
            if(!File.Exists(file)){
                lock(sync)RecoverRestore();
                BackupCore(file,managedSnapshot:name,daily:true);
            }else{
                bool managed;
                try{managed=ManagedManifest(new FileInfo(file))!=null;}
                catch(Exception ex)when(ex is InvalidDataException or JsonException){managed=false;}
                if(!managed)throw new IOException("今日的备份文件名已被占用，请检查备份目录。");
            }
            // Keep today's verified recovery point open until rotation finishes.
            using var current=OpenDaily(file,name);
            var snapshots=Directory.EnumerateFiles(folder,prefix+"????-??-??.zip")
                .Where(p=>Path.GetFileName(p).StartsWith(prefix,StringComparison.Ordinal))
                .Select(p=>(Path:p,Date:DateTime.TryParseExact(Path.GetFileNameWithoutExtension(p)[prefix.Length..],
                    "yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var d)?d:DateTime.MinValue))
                .Where(x=>x.Date!=DateTime.MinValue && x.Date<=today).OrderByDescending(x=>x.Date).ToList();
            // Removing invalid dates can only add protection to other dates. Stop
            // at the last possible deletion, leaving older weekly/monthly ZIPs untouched.
            var protectedDates=Retained(snapshots);
            int last=snapshots.FindLastIndex(x=>!protectedDates.Contains(x.Path));
            if(last<0)return;
            using var rotation=new Rotation(this);
            var verified=snapshots.Take(last+1)
                .Where(x=>FileComparer.Equals(x.Path,file)||rotation.Check(x.Path)==SnapshotHealth.Complete).ToList();
            var keep=Retained(verified);
            foreach(var old in verified.Where(x=>!keep.Contains(x.Path)))rotation.Retire(old.Path);
        }
    }
    static HashSet<string> Retained(List<(string Path,DateTime Date)> snapshots)=>
        snapshots.Take(7).Select(x=>x.Path)
            .Concat(snapshots.GroupBy(x=>x.Date.AddDays(-((int)x.Date.DayOfWeek+6)%7)).Take(4).Select(g=>g.First().Path))
            .Concat(snapshots.GroupBy(x=>(x.Date.Year,x.Date.Month)).Take(12).Select(g=>g.First().Path)).ToHashSet(FileComparer);

    // Only the previously verified, incomplete daily ZIP may be replaced.
    // Keep it outside rotation in case it holds the last copy of other data.
#if LIBRARY_CHECKS
    internal
#endif
    static void PublishDailyRepair(string draft,string path,byte[] previous)
    {
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("今日的备份位置已变化，请检查备份目录。");
        using var held=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        if(!SHA256.HashData(held).AsSpan().SequenceEqual(previous))
            throw new IOException("今日的备份已变化，未替换文件。");
        File.Replace(draft,path,path+".incomplete-"+Guid.NewGuid().ToString("N")+".zip");
    }

    FileStream OpenDaily(string file,string name)
    {
        var current=File.OpenRead(file);
        try{
            var health=VerifyManaged(file);
            if(health==SnapshotHealth.Complete)return current;
            // Only a known, otherwise verified daily archive with missing or damaged
            // registered pictures can be superseded. Never replace a foreign
            // file, a failed integrity check or an inaccessible archive.
            if(health==SnapshotHealth.Incomplete){
                var previous=SHA256.HashData(current);
                current.Dispose();
                lock(sync)RecoverRestore();
                BackupCore(file,managedSnapshot:name,daily:true,repairDaily:previous);
                current=File.OpenRead(file);
                if(VerifyManaged(file)==SnapshotHealth.Complete)return current;
            }
            throw new IOException("今日的自动备份未通过完整性检查，已保留原文件和较早的备份。");
        }catch{current.Dispose();throw;}
    }

    SnapshotHealth VerifyManaged(string path)=>VerifyArchive(path,Path.GetFileName(path));

    SnapshotHealth VerifyArchive(string path,string? expectedName,CancellationToken cancellation=default,HashSet<string>? decoded=null)
    {
        try{
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return SnapshotHealth.Unverified;
            using var stage=new WorkDirectory(root);
            var stored=Stage(path,stage.Name,verifyOnly:true,expectedName:expectedName,cancellation:cancellation,decoded:decoded);
            return Health(stored.Missing,stored.Damaged,stored.Unknown);
        }catch(Exception e)when(e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or SqliteException){
            return SnapshotHealth.Unverified;
        }
    }
    static Manifest? ReadManifest(ZipArchiveEntry entry)
    {
        using var contents=entry.Open();
        var bytes=new byte[checked((int)entry.Length)];
        try{
            contents.ReadExactly(bytes);
            if(contents.ReadByte()!=-1)throw new InvalidDataException("备份清单大小与声明不一致。");
            return JsonSerializer.Deserialize<Manifest>(bytes,StrictJson);
        }catch(EndOfStreamException e){
            throw new InvalidDataException("备份清单不完整。",e);
        }catch(JsonException e){
            throw new InvalidDataException("无法读取备份清单。",e);
        }
    }
    // A rollback materializes the old local copies too. Carry forward only
    // receipts proven by two verified entries in this snapshot, never by
    // inspecting the machine's existing files or the previous storage root.
    static void RestoreReceipts(LibraryState state,Manifest manifest,string folder)
    {
        var copies=state.Gallery.RetainedCopies;
        if(copies.Count==0)return;
        if(!manifest.BeforeRestore){copies.Clear();return;}
        var files=new Dictionary<string,string>(manifest.Files,FileComparer);
        var owners=state.Captures.ToLookup(row=>row.Id);
        var paths=copies.ToLookup(MigrationPath,FileComparer);
        var live=new HashSet<string>(FileComparer);
        void Keep(string? path){if(GalleryPaths.ArtworkName(folder,path) is {} name)live.Add(name);}
        foreach(var row in state.Captures)live.Add(row.Path.Replace('\\','/'));
        Keep(state.Prefs.HeroImage);
        foreach(var season in state.Seasons){Keep(season.Cover);Keep(season.Background);}
        copies.RemoveAll(copy=>MigrationPath(copy) is not {} name||live.Contains(name)||paths[name].Count()!=1||
            !files.TryGetValue(name,out var hash)||hash!=copy.Sha256||
            owners[copy.CaptureId].Take(2).ToArray() is not [var owner]||
            LocalPicture(owner) is not {} current||!files.TryGetValue(current,out var activeHash)||activeHash!=hash);
    }

    (LibraryState State,int Missing,int Damaged,int Unknown) Stage(string path,string folder,bool durable=false,
        bool verifyOnly=false,string? expectedName=null,CancellationToken cancellation=default,HashSet<string>? decoded=null)
    {
        using var zip=ZipFile.OpenRead(path);
        if(zip.GetEntry(ManifestName) is not {Length: >= 0 and <= ManifestByteLimit} manifestEntry || zip.Entries.Count>ArchiveEntryLimit)
            throw new InvalidDataException("备份缺少有效清单。");
        var manifest=ReadManifest(manifestEntry);
        if(manifest is null||manifest.Version!=Version||manifest.Files?.ContainsKey(DbName)!=true||
            verifyOnly&&manifest.ManagedSnapshot!=expectedName)
            throw new InvalidDataException("无法识别备份格式。");
        var known=new HashSet<string>(FileComparer);
        var damaged=new HashSet<string>(FileComparer);
        var drive=Path.GetPathRoot(folder)!;
        if(drive.StartsWith(@"\\?\",StringComparison.Ordinal))drive=drive[4..];
        long remaining=ArchiveByteLimit,free=Math.Max(0,new DriveInfo(drive).AvailableFreeSpace-(64L<<20));
        var buffer=new byte[65536];
        foreach(var entry in zip.Entries){
            if(entry==manifestEntry)continue;
            var name=entry.FullName;
            if(!known.Add(name)||!manifest.Files.TryGetValue(name,out string? expected)||(name!=DbName&&!Asset(name)))
                throw new InvalidDataException("备份清单包含重复或无效路径。");
            // Rotation verifies every byte but only needs a physical database for SQLite.
            bool materialize=!verifyOnly||name==DbName;
            if(entry.Length<0||entry.Length>EntryByteLimit(name)||(remaining-=entry.Length)<0||materialize&&(free-=entry.Length)<0)
                throw new InvalidDataException("备份项目过大或剩余空间不足。");
            var target=Path.GetFullPath(Path.Combine(folder,name));
            if(!target.StartsWith(folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("备份路径越界。");
            if(materialize)Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input=entry.Open();
            using var output=materialize?new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None):null;
            var probe=Probe(name,entry.Length);
            if(Copy(input,output??Stream.Null,entry.Length,buffer,cancellation,probe)!=expected||output!=null&&output.Length!=entry.Length)
                throw new InvalidDataException("文件校验不一致，已取消本次恢复。");
            if(probe is {Complete:false})damaged.Add(name);
            if(durable)output?.Flush(flushToDisk:true);
        }
        if(known.Count!=manifest.Files.Count||verifyOnly&&known.SelectMany(AssetParents).Any(known.Contains))
            throw new InvalidDataException("备份文件不完整或路径冲突。");
        using var source=Open(Path.Combine(folder,DbName),SqliteOpenMode.ReadOnly);
        CheckIntegrity(source);
        var restored=Decode(Rows(source));
        // A backup should not cause a program on another machine to launch,
        // resume playback, or contact a proxy without the user's choice.
        restored.Prefs.External="";
        restored.Prefs.Resume=false;
        restored.Prefs.BackupFolder="";
        restored.Prefs.WatchFolders=false;
        // Never consult the old drive at restore time, even during preview.
        // The original setting is a hint, never a grant to write there.
        if(restored.Gallery.StorageRoot!="")restored.Gallery.RestoredRoot=restored.Gallery.StorageRoot;
        restored.Gallery.StorageRoot="";
        // A restored profile is a new boundary for any local deletion journal.
        restored.Gallery.DeleteReceipt=Guid.NewGuid().ToString("N");
        var missing=new HashSet<string>(manifest.MissingPictures??[],FileComparer);
        // Old archives did not enumerate missing local files. Preserve those
        // rows and surface any gap at preview time without reading a live path.
        foreach(var row in restored.Captures)
            if(row.StorageRoot==""&&LocalPicture(row) is {} name&&!known.Contains(name))missing.Add(name);
        if(missing.Overlaps(known))throw new InvalidDataException("失联图片清单异常。");
        foreach(var picture in restored.Captures.Where(row=>row.StorageRoot!="")){
            if(manifest.GalleryBucket is not {} bucket||bucket.Split('/') is not ["shots",var id,""]||
                !Guid.TryParseExact(id,"N",out _))throw new InvalidDataException("备份图库位置无效。");
            picture.Path=PackedPicture(bucket,picture);
            if(!known.Contains(picture.Path)&&!missing.Contains(picture.Path))
                throw new InvalidDataException("备份缺少自定义位置的图库原图。");
            picture.StorageRoot="";
        }
        // Recompute from bytes even for old manifests or a stale warning.
        // External paths have already been mapped to local ZIP entry names.
        int unknown=0;
        var registered=new HashSet<string>(FileComparer);
        foreach(var row in restored.Captures){
            if(LocalPicture(row) is {} local)registered.Add(local);
            else unknown++;
        }
        damaged.IntersectWith(registered);
        if(decodePicture!=null){
            foreach(var name in registered){
                cancellation.ThrowIfCancellationRequested();
                if(damaged.Contains(name)||!known.TryGetValue(name,out var actual))continue;
                string hash=manifest.Files[actual];
                if(decoded?.Contains(hash)==true)continue;
                using var image=verifyOnly?PictureStream(zip.GetEntry(actual)!,folder,buffer,hash,cancellation)
                    :File.OpenRead(Path.Combine(folder,actual));
                switch(CheckPicture(image)){
                    case SnapshotHealth.Incomplete:damaged.Add(name);break;
                    case SnapshotHealth.Unverified:unknown++;break;
                    case SnapshotHealth.Complete:decoded?.Add(hash);break;
                }
            }
        }
        RestoreReceipts(restored,manifest,folder);
        ResetRestoredNetwork(restored.Prefs);
        // An explicit rollback must survive the next launch, even when the ZIP was renamed.
        if(manifest.BeforeExtras)restored.BonusLayoutReviewed=true;
        return (restored,missing.Count,damaged.Count,unknown);
    }

    // WIC requires a seekable stream. Buffer one small image, or spool
    // a larger one to a private, automatically removed staging file.
    static Stream PictureStream(ZipArchiveEntry entry,string folder,byte[] buffer,string digest,CancellationToken cancellation)
    {
        using var input=entry.Open();
        Stream result=entry.Length<=1<<20?new MemoryStream((int)entry.Length):
            new FileStream(Path.Combine(folder,"picture.tmp"),FileMode.CreateNew,FileAccess.ReadWrite,
                FileShare.None,65536,FileOptions.DeleteOnClose);
        try{
            if(Copy(input,result,entry.Length,buffer,cancellation)!=digest)
                throw new InvalidDataException("解码时图片内容发生变化。");
            return result;
        }catch{result.Dispose();throw;}
    }

    public string Preview(string path)
    {
        using var stage=new WorkDirectory(root);
        var (s,missing,damaged,unknown)=Stage(path,stage.Name);
        string gallery=s.Gallery.RestoredRoot!=""?"图库将恢复到本机资料目录，自定义位置需重新选择。":"";
        if(missing>0)gallery+=$"有 {missing} 张失联图片仅保留记录，请重新定位。";
        if(damaged>0)gallery+=$"有 {damaged} 张损坏图片。将保留现有文件和登记，恢复后请重新定位原图。";
        if(unknown>0)gallery+=$"有 {unknown} 张图片暂时无法核验，请检查原图。";
        return $"含 {s.Seasons.Count} 季、{s.History.Count} 条历史、{s.Captures.Count} 张截图。恢复将替换当前档案和设置，并保留恢复前快照。{gallery}自动联网、文件夹监控、代理、外部播放器和备份路径等需要重新设置。请仅选择可信备份。";
    }

    public LibraryState Restore(string path)
    {
        lock(archiveSync)lock(sync){
            RecoverRestore();
            var id=Guid.NewGuid().ToString("N");
            using var work=new WorkDirectory(root,".restore-"+id);
            var incoming=Directory.CreateDirectory(Path.Combine(work.Name,"incoming")).FullName;
            var previous=Directory.CreateDirectory(Path.Combine(work.Name,"previous")).FullName;
            var restored=Stage(path,incoming,durable:true).State;
            var oldFiles=Assets(root).Select(x=>x.name).ToHashSet(FileComparer);
            var newFiles=Assets(incoming).Select(x=>x.name).ToArray();
            var newDirectories=new HashSet<string>(FileComparer);
            foreach(var name in newFiles){
                if(Attributes(LiveRestorePath(name))?.HasFlag(FileAttributes.Directory)==true)
                    throw new IOException("恢复文件与现有目录同名。");
                foreach(var parent in AssetParents(name)){
                    var attrs=Attributes(Path.Combine(root,parent));
                    if(attrs?.HasFlag(FileAttributes.Directory)==true)continue;
                    if(attrs!=null&&!oldFiles.Contains(parent))throw new IOException("恢复目录与现有文件同名。");
                    newDirectories.Add(parent);
                }
            }
            var pre=Path.Combine(root,"backups",$"恢复前-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{id}.zip");
            string externalBucket=BackupCore(pre,beforeRestore:true).Bucket;
            using(var snapshot=ZipFile.OpenRead(pre))
                if(!oldFiles.SetEquals(snapshot.Entries.Select(e=>e.FullName).Where(name=>Asset(name)&&
                    !name.StartsWith(externalBucket,StringComparison.Ordinal))))
                    throw new IOException("备份过程中本地资料发生了变化，请重试。");

            // Publish the complete plan before the first live file is moved.
            var journal=new RestoreJournal(id,oldFiles.ToArray(),newFiles,newDirectories.OrderByDescending(x=>x.Length).ToArray());
            string draft=Path.Combine(work.Name,"journal.json");
            using(var output=new FileStream(draft,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                JsonSerializer.Serialize(output,journal);
                if(output.Length>JournalByteLimit)throw new InvalidDataException("恢复记录超过大小限制。");
                output.Flush(flushToDisk:true);
            }
            File.Move(draft,Path.Combine(root,RestoreJournalName));
            work.Keep=true;
            try{
                foreach(var name in journal.Previous){
                    var target=Path.Combine(previous,name);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(LiveRestorePath(name),target);
                }
                foreach(var name in journal.Incoming){
                    var target=LiveRestorePath(name);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(Path.Combine(incoming,name),target);
                }
                WriteRows(Encode(restored),full:true,restoreId:id);
            }catch(Exception failure){
                try{
                    if(RestoreWasCommitted(id)){
                        FinishCommittedRestore(work.Name);
                        return restored;
                    }
                    UndoRestore(journal,work.Name);
                    FinishRestore(work.Name);
                }catch(Exception rollbackFailure){
                    throw new IOException($"恢复尚待回滚。重新打开应用可重试回滚，完整快照位于 {pre}。",new AggregateException(failure,rollbackFailure));
                }
                throw;
            }
            FinishCommittedRestore(work.Name);
            return restored;
        }
    }

    static IEnumerable<string> AssetParents(string name)
    {
        for(int sep=name.LastIndexOf('/');sep>=0;sep=name.LastIndexOf('/',sep-1))
            yield return name[..sep];
    }

    static FileAttributes? Attributes(string path)
    {
        try{return File.GetAttributes(path);}
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }

    string LiveRestorePath(string name)
    {
        foreach(var part in AssetParents(name).Reverse().Append(name))
            if(Attributes(Path.Combine(root,part))?.HasFlag(FileAttributes.ReparsePoint)==true)
                throw new InvalidDataException("恢复路径包含链接。");
        return Path.Combine(root,name);
    }

    void MarkRestoreCommitted(SqliteTransaction transaction,string id)
    {
        using var cmd=db.CreateCommand();
        cmd.Transaction=transaction;
        cmd.CommandText="CREATE TABLE IF NOT EXISTS restore_commit (id TEXT NOT NULL); DELETE FROM restore_commit; INSERT INTO restore_commit(id) VALUES ($id);";
        cmd.Parameters.AddWithValue("$id",id);
        cmd.ExecuteNonQuery();
    }

    bool RestoreWasCommitted(string id)
    {
        if(Convert.ToInt64(Execute(db,"SELECT COUNT(*) FROM sqlite_schema WHERE name='restore_commit' AND type='table';"))==0)return false;
        return string.Equals(Execute(db,"SELECT id FROM restore_commit;") as string,id,StringComparison.Ordinal);
    }

    void RecoverRestore()
    {
        var file=Path.Combine(root,RestoreJournalName);
        var attrs=Attributes(file);
        if(attrs==null)return;
        if((attrs.Value&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0||new FileInfo(file).Length>JournalByteLimit)
            throw new InvalidDataException("恢复记录无效。");
        RestoreJournal? journal;
        using(var input=File.OpenRead(file))journal=JsonSerializer.Deserialize<RestoreJournal>(input,StrictJson);
        if(journal==null||!Guid.TryParseExact(journal.Id,"N",out _)||journal.Incoming==null||journal.Previous==null||journal.NewDirectories==null||
            !journal.Incoming.Concat(journal.Previous).All(name=>name!=null&&Asset(name))||
            !journal.NewDirectories.All(journal.Incoming.SelectMany(AssetParents).ToHashSet(FileComparer).Contains))
            throw new InvalidDataException("恢复记录无效。");
        var work=Path.Combine(root,".restore-"+journal.Id);
        if(RestoreWasCommitted(journal.Id)){
            FinishCommittedRestore(work);
            return;
        }
        UndoRestore(journal,work);
        FinishRestore(work);
    }

    void UndoRestore(RestoreJournal journal,string work)
    {
        string incoming=Path.Combine(work,"incoming");
        string previous=Path.Combine(work,"previous");
        foreach(var folder in new[]{work,incoming,previous})
            if(Attributes(folder) is not { } attrs||(attrs&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new InvalidDataException("找不到可用的恢复暂存目录。");

        // A move is atomic on the data volume. Its source is the progress record,
        // so repeating recovery after another interruption is safe.
        foreach(var name in journal.Incoming.Reverse()){
            var staged=Path.Combine(incoming,name);
            if(Attributes(staged)==null)File.Move(LiveRestorePath(name),staged);
        }
        foreach(var name in journal.NewDirectories){
            var directory=LiveRestorePath(name);
            if(!Directory.Exists(directory))continue;
            try{Directory.Delete(directory);}
            catch(IOException)when(Directory.EnumerateFileSystemEntries(directory).Any()){}
        }
        foreach(var name in journal.Previous.Reverse()){
            var staged=Path.Combine(previous,name);
            if(Attributes(staged)!=null)File.Move(staged,LiveRestorePath(name));
        }
    }

    void FinishRestore(string work)
    {
        File.Delete(Path.Combine(root,RestoreJournalName));
        TryDeleteWorkDirectory(work);
    }

    void FinishCommittedRestore(string work)
    {
        // A blocked cleanup can be retried on startup. The committed database
        // and live assets are already usable.
        try{FinishRestore(work);}
        catch(IOException){}
        catch(UnauthorizedAccessException){}
    }
}
