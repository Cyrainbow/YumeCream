using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using AnimeDesk;
using Microsoft.Data.Sqlite;

internal static class LegacyChecks
{
    public static void Run(string[] args)
    {
        if(args.Length!=3||args[0] is not ("restore" or "reopen"))
            throw new ArgumentException("LegacyChecks restore|reopen backup.zip isolated-directory");

        var mode=args[0];
        var archivePath=Path.GetFullPath(args[1]);
        var run=Path.GetFullPath(args[2]);
        var destination=Path.Combine(run,"restored");
        var baselinePath=Path.Combine(run,"baseline.sqlite3");
        var version=typeof(Store).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Assert(typeof(Store).Assembly.GetName().Version>=new Version(0,2,0),$"Expected production 0.2.0 or later, loaded {version}");
        Console.WriteLine($"Process {Environment.ProcessId}, YumeCream {version}, {mode}");
        Console.WriteLine(destination);

        using var archive=ZipFile.OpenRead(archivePath);
        if(mode=="restore"){
            Assert(!Directory.Exists(destination),"Recovery test needs a fresh target folder");
            archive.GetEntry("library.sqlite3")!.ExtractToFile(baselinePath);
        }

        var baseline=ReadRecords(baselinePath);
        var previousSettings=baseline["library"].Single().GetProperty("Prefs");
        Assert(previousSettings.GetProperty("AutoMetadata").GetBoolean()&&previousSettings.GetProperty("AutoCalendar").GetBoolean()&&
            previousSettings.GetProperty("AutoDiscovery").GetBoolean()&&previousSettings.GetProperty("NotifyAiring").GetBoolean()&&
            !string.IsNullOrEmpty(previousSettings.GetProperty("ProxyEndpoint").GetString()),"Old verification fixture expected opt-in settings");

        using var store=new Store(destination);
        if(mode=="restore"){
            store.Save(new(){Seasons=[new(){Id="fixture-replaced",Name="旧目标档案"}]});
            var preview=store.Preview(archivePath);
            Assert(preview.Contains($"含 {baseline["season"].Count} 季、{baseline["session"].Count} 条历史、{baseline["capture"].Count} 张截图。"),"Preview counts diverged from old SQLite records");
            Console.WriteLine(preview);
            Verify(store.Restore(archivePath));
        }
        Verify(store.Load());

        var snapshots=Directory.GetFiles(Path.Combine(destination,"backups"),"恢复前-*.zip");
        Assert(snapshots.Length==1&&store.Preview(snapshots.Single()).Contains("含 1 季、0 条历史、0 张截图。"),"Pre-restore snapshot could not be previewed");
        Assert(!File.Exists(Path.Combine(destination,".restore-pending.json"))&&!Directory.EnumerateDirectories(destination,".restore-*").Any(),"Unexpected pending restore");
        Console.WriteLine("PASS 0.1.4 settings, season records, history, screenshots and backup before restore");

        void Verify(LibraryState library)
        {
            var snapshot=JsonSerializer.SerializeToElement(library);
            var additions=new HashSet<string>{"Prefs","History","Seasons","Captures"};
            foreach(var field in baseline["library"].Single().EnumerateObject())
                if(!additions.Contains(field.Name))Match(field.Value,snapshot.GetProperty(field.Name),field.Name);

            var sensitive=new HashSet<string>{"AutoMetadata","AutoCalendar","AutoDiscovery","NotifyAiring","NotifyFinale","NotifyLocal",
                "WatchFolders","ProxyMode","ProxyEndpoint","Resume","External","BackupFolder"};
            var settings=snapshot.GetProperty("Prefs");
            foreach(var field in previousSettings.EnumerateObject())
                if(!sensitive.Contains(field.Name))Match(field.Value,settings.GetProperty(field.Name),"Prefs."+field.Name);
            foreach(var key in sensitive){
                var stored=settings.GetProperty(key);
                if(stored.ValueKind==JsonValueKind.String)Assert(stored.GetString()==(key=="ProxyMode"?"系统":""),$"Sensitive setting {key} was not reset");
                else Assert(!stored.GetBoolean(),$"Sensitive setting {key} was not reset");
            }

            MatchRows(baseline["season"],snapshot.GetProperty("Seasons"),"Seasons");
            MatchRows(baseline["session"],snapshot.GetProperty("History"),"History");
            MatchRows(baseline["capture"],snapshot.GetProperty("Captures"),"Captures");
            var sample=library.Seasons.Single(season=>season.Name=="潮声来信");
            Assert(sample.Manual&&sample.Status=="看完"&&sample.Rating==9&&sample.Favorite&&sample.Collections.Count==2&&
                sample.Draft=="先存一段中文长评。\n重开后继续写。","Known 0.1.4 season details were not preserved");

            var assets=archive.Entries.Where(entry=>entry.FullName is not ("manifest.json" or "library.sqlite3")).ToArray();
            foreach(var entry in assets){
                using var original=entry.Open();
                using var restored=File.OpenRead(Path.Combine(destination,entry.FullName));
                Assert(SHA256.HashData(original).SequenceEqual(SHA256.HashData(restored)),"Restored attachment bytes did not match the old backup");
            }
            Console.WriteLine($"Matched {library.Seasons.Count} seasons, {library.History.Count} sessions, {library.Captures.Count} screenshots, {assets.Length} assets, {previousSettings.EnumerateObject().Count()} original settings checked");
        }
    }

    static Dictionary<string,List<JsonElement>> ReadRecords(string file)
    {
        var records=new Dictionary<string,List<JsonElement>>();
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString());
        db.Open();
        using var cmd=db.CreateCommand();
        cmd.CommandText="PRAGMA user_version";
        Assert((long)cmd.ExecuteScalar()! == 1,"Expected old SQLite schema format 1");
        cmd.CommandText="SELECT kind,payload FROM records ORDER BY rowid";
        using var rows=cmd.ExecuteReader();
        while(rows.Read()){
            var kind=rows.GetString(0);
            if(!records.TryGetValue(kind,out var values))records.Add(kind,values=[]);
            using var json=JsonDocument.Parse(rows.GetString(1));
            values.Add(json.RootElement.Clone());
        }
        return records;
    }

    static void MatchRows(List<JsonElement> expected,JsonElement actual,string label)
    {
        Assert(actual.GetArrayLength()==expected.Count,$"{label} count differs from the archived records");
        for(int i=0;i<expected.Count;i++)Match(expected[i],actual[i],$"{label}[{i}]");
    }

    static void Match(JsonElement expected,JsonElement actual,string label)
    {
        Assert(expected.ValueKind==actual.ValueKind,$"{label} type changed");
        if(expected.ValueKind==JsonValueKind.Object){
            foreach(var field in expected.EnumerateObject()){
                Assert(actual.TryGetProperty(field.Name,out var value),$"Missing field {label}.{field.Name}");
                Match(field.Value,value,$"{label}.{field.Name}");
            }
        }else if(expected.ValueKind==JsonValueKind.Array){
            Assert(expected.GetArrayLength()==actual.GetArrayLength(),$"{label} length changed");
            for(int i=0;i<expected.GetArrayLength();i++)Match(expected[i],actual[i],$"{label}[{i}]");
        }else Assert(JsonElement.DeepEquals(expected,actual),$"{label} was modified");
    }

    static void Assert(bool condition,string message)
    {
        if(!condition)throw new InvalidOperationException(message);
    }
}
