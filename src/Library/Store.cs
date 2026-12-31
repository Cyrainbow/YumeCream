using Microsoft.Data.Sqlite;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace AnimeDesk;

/// <summary>
/// One row per aggregate. A season owns its nested episodes and versions, a session
/// owns wall-clock counters. Never serialize the whole library into a single blob.
/// Save compares canonical payloads and writes only changes in one transaction.
/// </summary>
public sealed partial class Store : IDisposable
{
    const int Version=1;
    const string DbName="library.sqlite3";
    readonly object sync=new();
    readonly string root;
    readonly SqliteConnection db;
    readonly bool interactive;
    Dictionary<(string Kind,string Id),string>? saved;

    static readonly JsonSerializerOptions HeaderOptions=HeaderJson();
    static JsonSerializerOptions HeaderJson()
    {
        var resolver=new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type=>{
            if(type.Type!=typeof(LibraryState))return;
            foreach(var prop in type.Properties)
                if(prop.Name is nameof(LibraryState.Seasons) or nameof(LibraryState.History) or nameof(LibraryState.Captures))
                    prop.ShouldSerialize=(_,_)=>false;
        });
        return new(){TypeInfoResolver=resolver};
    }

    static SqliteConnection Open(string file,SqliteOpenMode mode)
    {
        // SQLite opens the database and its journal with native Win32 calls.
        // Leave space for suffixes and preserve already-qualified device paths.
        bool longPath=OperatingSystem.IsWindows() && file.Length>=240;
        if(longPath){
            file=Path.GetFullPath(file);
            if(!file.StartsWith(@"\\?\",StringComparison.Ordinal) && !file.StartsWith(@"\\.\",StringComparison.Ordinal))
                file=file.StartsWith(@"\\",StringComparison.Ordinal) ? @"\\?\UNC\"+file[2..] : @"\\?\"+file;
        }
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=file,Pooling=false,Mode=mode,ForeignKeys=true,DefaultTimeout=5,
            Vfs=longPath ? "win32-longpath" : null
        }.ToString());
        try{
            db.Open();
            Execute(db,"PRAGMA trusted_schema=OFF;");
            return db;
        }catch{db.Dispose();throw;}
    }
    static object? Execute(SqliteConnection connection,string sql)
    {
        using var command=connection.CreateCommand();command.CommandText=sql;
        return command.ExecuteScalar();
    }
    public Store(string root):this(root,false){}
    readonly Action<Stream>? decodePicture;
    internal Store(string root,bool interactive=false,Action<Stream>? decodePicture=null)
    {
        this.decodePicture=decodePicture;
        this.interactive=interactive;
        this.root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        Directory.CreateDirectory(this.root);
        db=Open(Path.Combine(this.root,DbName),SqliteOpenMode.ReadWriteCreate);
        try{
            var version=Convert.ToInt32(Execute(db,"PRAGMA user_version;"));
            if(version>Version)throw new InvalidDataException("数据库来自更新的版本，请先升级程序。");
            if(version==0){
                if(Convert.ToInt64(Execute(db,"SELECT COUNT(*) FROM sqlite_schema WHERE type='table'"))>0)
                    throw new InvalidDataException("发现未知版本的数据，请先备份并检查原库。");
                Execute(db,"BEGIN;CREATE TABLE records (kind TEXT NOT NULL, id TEXT NOT NULL,payload TEXT NOT NULL CHECK(json_valid(payload)), PRIMARY KEY(kind,id));PRAGMA user_version=1;COMMIT;");
            }
            Execute(db,"PRAGMA journal_mode=WAL;");
            Execute(db,"PRAGMA synchronous=FULL;");
            RecoverRestore();
        }catch{db.Dispose();throw;}
    }
    public void Dispose(){lock(sync)db.Dispose();}

    static T Parse<T>(string payload) where T:class=>JsonSerializer.Deserialize<T>(payload)??throw new InvalidDataException("数据记录为空。");
    static Dictionary<(string Kind,string Id),string> Rows(SqliteConnection source)
    {
        var rows=new Dictionary<(string,string),string>();
        using var cmd=source.CreateCommand();
        cmd.CommandText="SELECT kind,id,payload FROM records ORDER BY rowid";
        using var reader=cmd.ExecuteReader();
        while(reader.Read())rows.Add((reader.GetString(0),reader.GetString(1)),reader.GetString(2));
        return rows;
    }
    static bool ValidArchive(DetachedVersion? version)
    {
        if(version?.File is not {Id.Length:>0,Path:not null,Fingerprint:not null,Played:not null} file)return false;
        if(file.ExcludedDuplicate)return file.Path!=""&&file.Overwritten==null;
        if(file.Overwritten is not {} old)return file.Fingerprint!="";
        if(file.Path!=""||string.IsNullOrWhiteSpace(old.Path)||old.Fingerprint!=file.Fingerprint)return false;
        // An unverified original is history only. Never let an empty proof
        // represent a live claim or authorize reattachment.
        return file.Fingerprint!=""||file.ConfirmedReplacementPath==null&&file.PendingReplacement==null;
    }

    static LibraryState ReadHeader(string payload)
    {
        try{return Parse<LibraryState>(payload);}
        catch(JsonException error)when(error.Path?.StartsWith("$.Prefs.Filters",StringComparison.Ordinal)==true){
            // Recover only malformed filter values. All other fields must still
            // pass normal deserialization and the existing structural checks.
            if(JsonNode.Parse(payload) is not JsonObject root||root["Prefs"] is not JsonObject prefs)throw;
            if(prefs["Filters"] is JsonObject filters){
                foreach(var (key,value) in filters.ToArray())
                    if(value?.GetValueKind()!=JsonValueKind.String)filters.Remove(key);
            }else prefs.Remove("Filters");
            return Parse<LibraryState>(root.ToJsonString());
        }
    }

    // Missing optional values in old records have the same defaults as omitted
    // properties. Never infer owners, version paths or manual field locks.
    static partial void NormalizeMetadata(Season season);
    static void NormalizeSeason(Season season,string id)
    {
        if(season.Id!=id||season.Name==null||season.Series==null||season.Locked==null||season.Episodes==null)
            throw new InvalidDataException("季度资料不完整。");
        season.Summary??="";
        season.Cover??="";
        season.Background??="";
        season.Aliases??=[];
        season.Aliases.RemoveAll(string.IsNullOrWhiteSpace);
        (season.Tags??=[]).RemoveAll(item=>item==null);
        (season.Collections??=[]).RemoveAll(item=>item==null);
        (season.Genres??=[]).RemoveAll(item=>item==null);
        foreach(var ep in season.Episodes){
            if(ep?.Files==null||ep.Files.Any(f=>f?.Path==null||f.ExcludedDuplicate||f.Overwritten!=null)||
                ep.DetachedVersions?.Any(v=>!ValidArchive(v))==true)
                throw new InvalidDataException("季度资料不完整。");
            ep.Name??="";
            ep.PreferredFileId??="";
            foreach(var version in Watch.AllVersions(ep))Watch.NormalizeCoverage(version,version.Duration);
        }
        NormalizeMetadata(season);
    }

    static LibraryState Decode(Dictionary<(string Kind,string Id),string> rows)
    {
        if(rows.Count==0)return new();
        if(!rows.TryGetValue(("library","main"),out var payload))throw new InvalidDataException("找不到有效的媒体库设置。");
        var state=ReadHeader(payload);
        if(state.Prefs==null||state.Roots==null||state.Roots.Contains(null!)||
            state.Seasons is not {Count:0}||state.History is not {Count:0}||state.Captures is not {Count:0}||
            state.FolderRules==null||state.FolderRules.Any(r=>r?.Folder==null||r.SeasonId==null)||
            state.IgnoredPaths==null||state.IgnoredPaths.Contains(null!))throw new InvalidDataException("媒体库资料不完整。");
        // Treat legacy null like an omitted layout. An empty list hides all rows by choice.
        state.Prefs.HomeRows??=new Settings().HomeRows;
        state.Prefs.HomeRows.RemoveAll(item=>item==null);
        state.Prefs.StartupPage??="首页";
        foreach(var (key,json) in rows){
            switch(key.Kind){
                case "library" when key.Id=="main":break;
                case "season":
                    Season season;
                    try{season=Parse<Season>(json);}
                    catch(JsonException error)when(error.Path?.Contains(".Played",StringComparison.Ordinal)==true){
                        throw new InvalidDataException("视频观看区间格式异常，请检查原始资料或选择其他备份。",error);
                    }
                    NormalizeSeason(season,key.Id);
                    state.Seasons.Add(season);break;
                case "session":
                    var session=Parse<WatchSession>(json);
                    if(session.Id!=key.Id)throw new InvalidDataException("历史记录不匹配。");
                    state.History.Add(session);break;
                case "capture":state.Captures.Add(Parse<Capture>(json));break;
                default:throw new InvalidDataException("存在无法识别的数据类型，请检查应用版本。");
            }
        }
        CaptureIdentity.FoldDuplicates(state.Captures);
        MediaPathClaims.MarkConflicts(state);
        return state;
    }
    public LibraryState Load()
    {
        lock(sync){saved=Rows(db);return Decode(saved);}
    }
    static Dictionary<(string Kind,string Id),string> Encode(LibraryState state)
    {
        var rows=new Dictionary<(string,string),string>{[("library","main")]=JsonSerializer.Serialize(state,HeaderOptions)};
        foreach(var season in state.Seasons)rows.Add(("season",season.Id),JsonSerializer.Serialize(season));
        foreach(var session in state.History)rows.Add(("session",session.Id),JsonSerializer.Serialize(session));
        for(int i=0;i<state.Captures.Count;i++)
            rows.Add(("capture",i.ToString(System.Globalization.CultureInfo.InvariantCulture)),JsonSerializer.Serialize(state.Captures[i]));
        return rows;
    }
    public void Save(LibraryState state)
    {
        EnterWrite();
        try{WriteRows(Encode(state),full:true);}
        finally{Monitor.Exit(sync);}
    }

    // A backup holds this monitor while copying SQLite. Neither a checkpoint
    // nor its full retry may queue the dispatcher behind that disk operation.
    void EnterWrite()
    {
        if(!Monitor.TryEnter(sync,interactive?0:Timeout.Infinite))throw new WriterBusy();
    }

    // Called for an already imported season. Seeking alone can update a file's
    // resume position without creating a watch history entry. The caller checks
    // that a positive session is still present in the live history list.
    public void SavePlayback(Season season, WatchSession session)
    {
        EnterWrite();
        try{
            saved??=Rows(db);
            if(!saved.ContainsKey(("season",season.Id)))return;
            var rows=new Dictionary<(string,string),string>{
                [("season",season.Id)]=JsonSerializer.Serialize(season)
            };
            if(session.Seconds>0&&double.IsFinite(session.Seconds)){
                if(session.SeasonId!=season.Id)throw new ArgumentException("观看记录与当前季度不匹配。",nameof(session));
                rows.Add(("session",session.Id),JsonSerializer.Serialize(session));
            }
            WriteRows(rows,full:false);
        }finally{Monitor.Exit(sync);}
    }

    internal sealed class WriterBusy():IOException("资料库正在使用中，请稍后重试。");

    SqliteTransaction BeginWrite(bool restoring)
    {
        if(!interactive||restoring)return db.BeginTransaction();
        // Microsoft.Data.Sqlite retries a busy BEGIN IMMEDIATE synchronously
        // (a zero command timeout means unlimited waiting). Reserve the WAL
        // writer in one native step inside the SAME managed transaction.
        // No rows change or triggers run. Never release and reacquire the lock
        // between this check and the real edits.
        var tx=db.BeginTransaction(deferred:true);
        try{
            var rc=SQLitePCL.raw.sqlite3_exec(db.Handle,"UPDATE records SET payload=payload WHERE 0");
            if((rc&255) is SQLitePCL.raw.SQLITE_BUSY or SQLitePCL.raw.SQLITE_LOCKED)throw new WriterBusy();
            SqliteException.ThrowExceptionForRC(rc,db.Handle);
            return tx;
        }catch{tx.Dispose();throw;}
    }

    // Both save paths share the same lock and transaction. Only advance the
    // comparison cache after commit so a failed checkpoint can safely retry.
    void WriteRows(Dictionary<(string Kind,string Id),string> rows,bool full,string? restoreId=null)
    {
        saved??=Rows(db);
        var update=rows.Keys.Where(k=>!saved.TryGetValue(k,out var val)||rows[k]!=val).ToArray();
        var remove=full?saved.Keys.Except(rows.Keys).ToArray():[];
        if(update.Length==0&&remove.Length==0&&restoreId==null)return;
        using var tx=BeginWrite(restoreId!=null);
        using var cmd=db.CreateCommand();
        cmd.Transaction=tx;
        var kind=cmd.Parameters.Add("$kind",SqliteType.Text);
        var id=cmd.Parameters.Add("$id",SqliteType.Text);
        cmd.CommandText="DELETE FROM records WHERE kind=$kind AND id=$id";
        foreach(var key in remove){kind.Value=key.Kind;id.Value=key.Id;cmd.ExecuteNonQuery();}
        cmd.CommandText="INSERT INTO records(kind,id,payload) VALUES($kind,$id,$payload) ON CONFLICT(kind,id) DO UPDATE SET payload=excluded.payload";
        var payload=cmd.Parameters.Add("$payload",SqliteType.Text);
        foreach(var key in update){
            kind.Value=key.Kind;id.Value=key.Id;payload.Value=rows[key];cmd.ExecuteNonQuery();
        }
        if(restoreId!=null)MarkRestoreCommitted(tx,restoreId);
        tx.Commit();
        if(full)saved=rows;
        else foreach(var key in update)saved[key]=rows[key];
    }
}
