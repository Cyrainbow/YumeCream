using Microsoft.CodeAnalysis.CSharp;
using static Architecture.Checks;

namespace Architecture;

internal static class Examples
{
    // Bind real WPF and SQLite reference assemblies from this build. No
    // window, database or native library is instantiated by these samples.
    internal static void Platforms(string[] references)
    {
        var valid=new Analysis("Allowed",[],references);
        valid.Add("src/Metadata/Match.cs","class MatchDialog { object Create()=>new System.Windows.Window(); }");
        valid.Add("src/Ui.cs","class Ui { object Create()=>new System.Windows.Window(); }");
        valid.Add("src/Settings/WindowsStartup.cs","namespace AnimeDesk; class WindowsStartup { object Read()=>Microsoft.Win32.Registry.CurrentUser; }");
        valid.Add("src/Gallery/GalleryView.cs","class GalleryView { object Create()=>new System.Windows.Controls.Image(); }");
        valid.Add("src/Gallery/Visual/Viewer.cs","class Viewer { object Create()=>new System.Windows.Controls.Image(); }");
        valid.Add("src/Playback/PlaybackOverlay.xaml.cs","class PlaybackOverlay : System.Windows.Window {}");
        valid.Add("src/Playback/PlayerCaptureUi.cs","class PlayerCaptureUi { void Focus(PlaybackOverlay overlay)=>overlay.Focus(); }");
        valid.Add("src/Playback/FrameImage.cs","using System.Windows.Media.Imaging; class FrameImage { void Read()=>new BitmapImage { CacheOption=BitmapCacheOption.OnLoad }.Freeze(); }");
        valid.Add("src/Library/Store.cs","namespace AnimeDesk; class Store { object Open()=>new Microsoft.Data.Sqlite.SqliteConnection(); }");
        valid.Add("src/Playback/MpvClient.cs","namespace AnimeDesk; class MpvClient { [System.Runtime.InteropServices.DllImport(\"libmpv-2.dll\")] static extern int mpv_initialize(); }");
        valid.Add("mini/MiniWindow.Native.cs","""
            namespace YumeCream.Mini;
            class MiniWindow {
                [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
                [System.Runtime.InteropServices.DllImport("dwmapi.dll",ExactSpelling=true)]
                static extern int DwmSetWindowAttribute(nint h,uint key,in int value,int size);
            }
            """);
        valid.Add("src/Library/Rule.cs","""
            using Unused=System.Func<System.Windows.Window>;
            using AlsoUnused=System.Collections.Generic.List<Microsoft.Data.Sqlite.SqliteConnection>;
            class Rule { const string Label="new System.Windows.Window()"; }
            """);
        var unexpected=valid.Check("legal adapters",null);
        if(unexpected.Count>0)throw new InvalidOperationException(string.Join("\n",unexpected));
        var invalid=new Analysis("Forbidden",[],references);
        invalid.Add("src/Gallery/Core/Query.cs","class Albums { object Create()=>new System.Windows.Window(); }");
        invalid.Add("src/Gallery/Core/Data.cs","class Data { object Open()=>new Microsoft.Data.Sqlite.SqliteConnection(); }");
        invalid.Add("src/Gallery/UI/Vault.cs","class Vault { object Open()=>new Microsoft.Data.Sqlite.SqliteConnection(); }");
        invalid.Add("src/Gallery/Files/Copy.cs","class Copy { object Create()=>new System.Windows.Window(); }");
        invalid.Add("src/Library/NewRule.cs","""
            using Dialog=System.Windows.Window;
            class NewRule {
                public void Run() {
                    _=new Dialog();
                    _=new Microsoft.Data.Sqlite.SqliteConnection();
                }
            }
            """);
        invalid.Add("src/Metadata/Matching/Search.cs","class Search { object Show()=>new System.Windows.Window(); }");
        invalid.Add("src/Metadata/Discovery/Board.cs","class Board { object Db()=>new Microsoft.Data.Sqlite.SqliteConnection(); }");
        invalid.Add("src/Metadata/Discovery/Poster.cs","class Poster { object Get()=>new System.Net.Http.HttpClient(); }");
        invalid.Add("src/Presentation/ShelfQuery.cs","class Query { object Create()=>new System.Windows.Window(); }");
        invalid.Add("src/Coordination/BackupCoordinator.cs","class BackupCoordinator { object Open()=>new Microsoft.Data.Sqlite.SqliteConnection(); }");
        invalid.Add("src/Settings/Panel.cs","class Panel { object Read()=>Microsoft.Win32.Registry.CurrentUser; }");
        invalid.Add("src/Playback/Capture/Publish.cs","""
            class Publish {
                object Show()=>new System.Windows.Window();
                object Save()=>new Microsoft.Data.Sqlite.SqliteConnection();
            }
            """);
        invalid.Add("src/Playback/PlayerState/Seek.cs","class Seek { object Open()=>new System.Windows.Window(); }");
        invalid.Add("src/Playback/FrameImage.cs","class FrameImage { object Open()=>new System.Windows.Window(); }");
        invalid.Add("src/Library/Indirect.cs","""
            using DialogFactory=System.Func<System.Windows.Window>;
            using Connections=System.Collections.Generic.List<Microsoft.Data.Sqlite.SqliteConnection>;
            class Indirect {
                public DialogFactory? Create { get; set; }
                public Connections Items { get; }=new();
                public Connections Other { get; }=new();
            }
            """);
        invalid.Add("mini/MiniWindow.Native.cs","""
            namespace YumeCream.Mini;
            class MiniWindow {
                [System.Runtime.InteropServices.DllImport("dwmapi.dll",ExactSpelling=true,EntryPoint="DwmFlush")]
                static extern int DwmSetWindowAttribute();
            }
            """);
        invalid.Add("mini/Other.cs","""
            namespace YumeCream.Mini;
            class Other {
                [System.Runtime.InteropServices.DllImport("dwmapi.dll",ExactSpelling=true)]
                static extern int DwmSetWindowAttribute(nint h,uint key,in int value,int size);
            }
            """);
        var blocked=invalid.Check("platform rejection fixture",null);
        if(blocked.Count!=20||
            !blocked.Any(x=>x.Contains("gallery -> Windows UI")&&x.Contains("Query.cs:1"))||
            !blocked.Any(x=>x.Contains("gallery -> SQLite")&&x.Contains("Data.cs:1"))||
            !blocked.Any(x=>x.Contains("gallery-ui -> SQLite")&&x.Contains("Vault.cs:1"))||
            !blocked.Any(x=>x.Contains("gallery-files -> Windows UI")&&x.Contains("Copy.cs:1"))||
            !blocked.Any(x=>x.Contains("metadata-match -> Windows UI")&&x.Contains("Search.cs:1"))||
            !blocked.Any(x=>x.Contains("metadata-discovery -> SQLite")&&x.Contains("Board.cs:1"))||
            !blocked.Any(x=>x.Contains("metadata-discovery -> direct HTTP")&&x.Contains("Poster.cs:1"))||!blocked.Any(x=>x.Contains("native import")&&x.Contains("MiniWindow.Native.cs:3"))||
            !blocked.Any(x=>x.Contains("frame-image -> Windows UI")&&x.Contains("FrameImage.cs:1"))||
            !blocked.Any(x=>x.Contains("capture -> Windows UI")&&x.Contains("Publish.cs:2"))||
            !blocked.Any(x=>x.Contains("capture -> SQLite")&&x.Contains("Publish.cs:3"))||
            !blocked.Any(x=>x.Contains("player-state -> Windows UI")&&x.Contains("Seek.cs:1"))||
            !blocked.Any(x=>x.Contains("query -> Windows UI")&&x.Contains("ShelfQuery.cs:1"))||
            !blocked.Any(x=>x.Contains("coordination -> SQLite")&&x.Contains("BackupCoordinator.cs:1"))||
            !blocked.Any(x=>x.Contains("settings-ui -> registry")&&x.Contains("Panel.cs:1"))||
            !blocked.Any(x=>x.Contains("native import")&&x.Contains("Other.cs:3"))||
            !blocked.Any(x=>x.Contains("Windows UI")&&x.Contains("NewRule.cs:4"))||
            !blocked.Any(x=>x.Contains("SQLite")&&x.Contains("NewRule.cs:5"))||
            !blocked.Any(x=>x.Contains("Windows UI")&&x.Contains("Indirect.cs:4"))||
            !blocked.Any(x=>x.Contains("SQLite")&&x.Contains("Indirect.cs:5")))
            throw new InvalidOperationException("Missing platform boundary diagnostics");
        Console.WriteLine("PASS WPF, SQLite and registry restrictions, mini frame DWM entry point and ownership, approved adapters and unused aliases.");
    }

    internal static List<string> Run(string name)
    {
        if(name is "policy" or "policy-cycle" or "policy-invalid"){
            var rules=new Dictionary<string,string[]>{
                {"screen",["feature"]},{"feature",["contract"]},{"contract",[]},{"isolated",[]}
            };
            // The observed graph stays acyclic. Only the permission changes.
            if(name=="policy-cycle")rules["contract"]=["screen"];
            if(name=="policy-invalid"){
                rules["screen"]=["feature","feature","contract","unknown"];
                rules.Remove("isolated");
                rules.Add("obsolete",["obsolete"]);
            }
            var policy=new ModulePolicy(rules);
            return policy.Validate(new HashSet<string>{"screen","feature","contract","isolated"},
                new HashSet<(string,string)>{("screen","feature"),("feature","contract")});
        }
        if(name=="allowed-projects")
            return new[]{ProjectViolation(App,Mini,true),ProjectViolation("tests/BackupChecks/BackupChecks.csproj",App,false)}
                .OfType<string>().ToList();
        if(name=="project-direction")
            return new[]{ProjectViolation(App,Mini,false),ProjectViolation(Mini,App,true),
                ProjectViolation("tests/Playback/PlaybackChecks.csproj",App,false)}.OfType<string>().ToList();
        if(name=="projects"){
            var graph=new Graph();
            graph.Add("shell","helper","build-only Shell.csproj:5");
            graph.Add("helper","shell","compile Helper.csproj:4");
            return graph.Cycles("project").ToList();
        }
        var scan=new Analysis("Fixture",[],[typeof(object).Assembly.Location,
            typeof(Enumerable).Assembly.Location,System.Reflection.Assembly.Load("System.Runtime").Location,
            System.Reflection.Assembly.Load("System.Collections").Location,typeof(System.Net.Http.HttpClient).Assembly.Location],
            name=="conditional-writes"?LanguageVersion.Preview:LanguageVersion.Default);
        if(name is "collections" or "aliases" or "conditional-writes" or "safe-collections" or "transaction")
            scan.Add("src/Models.cs","""
                using System.Collections.Generic;
                namespace AnimeDesk;
                class LibraryState {
                    public List<int> History {get;set;}=[];
                    public List<Season> Seasons {get;set;}=[];
                    public HashSet<int> Captures {get;}=[];
                }
                class Season { public List<Episode> Episodes {get;set;}=[]; }
                class Episode { public List<int> Files {get;set;}=[]; }
                class Settings { public Dictionary<string,string> Filters {get;set;}=[]; }
                """);
        if(name is "gallery" or "gallery-direction"){
            scan.Add("src/Models.cs","""
                using System.Collections.Generic;
                namespace AnimeDesk;
                class GallerySettings { public bool Blur {get;set;} public List<string> Albums {get;}=[]; public string StorageRoot {get;set;}=""; public string DeleteReceipt {get;set;}=""; public List<string> RetainedCopies {get;}=[]; }
                class Capture { public string Id {get;set;}=""; public List<string> AlbumIds {get;}=[]; }
                class LibraryState { public GallerySettings Gallery {get;set;}=new(); public List<Capture> Captures {get;}=[]; }
                """);
            scan.Add("src/Gallery/Core/Albums.cs","""
                namespace AnimeDesk;
                class GalleryArchive(System.Collections.Generic.List<Capture> records,GallerySettings settings) {
                    public void EnsureCaptureIds()=>settings.DeleteReceipt="generated";
                    public void AddImports(Capture row)=>records.Add(row);
                    public void Relocate(string path)=>settings.StorageRoot=path;
                    public void Remove(Capture row)=>records.Remove(row);
                    public void CreateAlbum(string id){ settings.Albums.Add(id);records[0].AlbumIds.Add(id); }
                    public void SetDisplay(bool blur)=>settings.Blur=blur;
                }
                """);
            scan.Add("src/Gallery/Files/GalleryCopies.cs","namespace AnimeDesk; class GalleryCopies { public void Publish(string a,string b)=>System.IO.File.Copy(a,b); }");
            scan.Add("src/Gallery/Files/GalleryRecovery.cs","namespace AnimeDesk; class GalleryRecovery { public static void Recover(){} }");
            scan.Add("src/Gallery/Files/GalleryRecycle.cs","""
                using System.Runtime.InteropServices;
                namespace AnimeDesk;
                class GalleryRecycle {
                    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
                    [DllImport("shell32.dll",ExactSpelling=true)] static extern int SHCreateItemFromParsingName();
                    public static void Send()=>SHCreateItemFromParsingName();
                }
                """);
        }
        switch(name){
            case "gallery":
                scan.Add("src/GalleryHost.cs","namespace AnimeDesk; class Shell { GalleryArchive Compose(LibraryState s)=>new(s.Captures,s.Gallery); }");
                scan.Add("src/Gallery/Files/GalleryFiles.cs","""
                    namespace AnimeDesk;
                    class GalleryFiles {
                        void Manage(GalleryArchive a,Capture row){
                            new GalleryCopies().Publish("source","copy");
                            a.AddImports(row); a.Relocate("copy");
                            GalleryRecovery.Recover(); a.EnsureCaptureIds(); GalleryRecycle.Send(); a.Remove(row);
                        }
                    }
                    """);
                scan.Add("src/Gallery/UI/Page.cs","namespace AnimeDesk; class Page { void Edit(GalleryArchive a){ a.SetDisplay(true);a.CreateAlbum(\"album\"); } }");
                scan.Add("src/Gallery/Visual/GalleryThumbnails.cs","namespace AnimeDesk; class GalleryThumbnails { void Purge(System.IO.FileInfo cache)=>cache.Delete(); }");
                scan.Add("src/Library/Backup.cs","namespace AnimeDesk; class Store { void Restore(LibraryState s){ s.Gallery.StorageRoot=string.Empty; s.Gallery.RetainedCopies.Clear(); s.Gallery.DeleteReceipt=string.Empty; } }");
                break;
            case "gallery-direction":
                scan.Add("src/Playback/PlayerWindow.cs","namespace AnimeDesk; class PlayerWindow {}");
                scan.Add("src/Gallery/Core/Query.cs","namespace AnimeDesk; class Query { bool Read(PlayerWindow p,string path)=>System.IO.File.Exists(path); }");
                scan.Add("src/GalleryHost.cs","""
                    namespace AnimeDesk;
                    class Shell {
                        void Bypass(GalleryArchive a,LibraryState s,GallerySettings options,Capture row){
                            s.Gallery.Blur=true;
                            var albums=options.Albums;albums.Clear();
                            row.Id="duplicate";
                            a.SetDisplay(false);
                            a.Remove(row);
                            GalleryRecycle.Send();
                            System.IO.File.Delete("original");
                            a.EnsureCaptureIds();
                            options.DeleteReceipt="";
                            options.RetainedCopies.Clear();
                            GalleryRecovery.Recover();
                        }
                    }
                    """);
                scan.Add("src/Gallery/UI/Page.cs","""
                    namespace AnimeDesk;
                    class Page {
                        void Bypass(GalleryArchive a,LibraryState s,Capture row){
                            var ids=row.AlbumIds;ids.Clear();
                            _=s.Captures;
                            a.AddImports(row);a.Relocate("");
                            new GalleryCopies().Publish("source","copy");
                            System.IO.File.Move("source","copy");
                        }
                    }
                    """);
                scan.Add("src/Gallery/Files/Other.cs","""
                    using System.Runtime.InteropServices;
                    namespace AnimeDesk;
                    class Other {
                        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
                        [DllImport("shell32.dll",ExactSpelling=true)] static extern int SHCreateItemFromParsingName();
                    }
                    """);
                break;
            case "gallery-native":
                scan.Add("src/Gallery/Files/GalleryRecovery.cs","namespace AnimeDesk; class GalleryRecovery { public static void Recover(){} }");
            scan.Add("src/Gallery/Files/GalleryRecycle.cs","""
                    using System.Runtime.InteropServices;
                    namespace AnimeDesk;
                    class GalleryRecycle {
                        [DllImport("shell32.dll",ExactSpelling=true)] static extern int SHCreateItemFromParsingName();
                        [DllImport("shell32.dll",ExactSpelling=true,EntryPoint="SHFileOperationW")] static extern int SHCreateItemFromParsingName(int x);
                    }
                    """);
                break;
            case "ambient-access":
                scan.Add("src/Models.cs","class Profile {}");
                scan.Add("src/Ui.cs","class View { public Profile Open()=>new(); }");
                scan.Add("src/Metadata/BangumiClient.cs","class Client {}");
                scan.Add("src/Presentation/NavigationState.cs","class Navigation { public Client Request()=>new(); }");
                break;
            case "new-query":
                scan.Add("src/Models.cs","namespace AnimeDesk; class Season { public string Name {get;set;}=string.Empty; }");
                scan.Add("src/Presentation/OtherQuery.cs","namespace AnimeDesk; class OtherQuery { void Change(Season s)=>s.Name=string.Empty; }");
                break;
            case "collections":
                scan.Add("src/Gallery/GalleryArchive.cs","namespace AnimeDesk; class GalleryArchive { void Clear(LibraryState data)=>data.Seasons.Clear(); }");
                scan.Add("src/Settings/Panel.cs","namespace AnimeDesk; class Panel { void Clear(LibraryState data)=>data.Seasons.Clear(); }");
                scan.Add("src/Media.cs","""
                    namespace AnimeDesk;
                    class Shell {
                        void Edit(LibraryState state,Season season,Episode episode,Settings prefs){
                            var data=state;
                            data.Seasons.Clear();
                            season.Episodes.Remove(episode);
                            episode.Files[0]=5;
                            prefs.Filters.Clear();
                        }
                    }
                    """);
                break;
            case "conditional-writes":
                scan.Add("src/Settings/Panel.cs","""
                    using System.Collections.Generic;
                    namespace AnimeDesk;
                    class Panel {
                        void Edit(LibraryState state,Settings prefs){
                            state.History?[0]=1;
                            prefs.Filters?["k"]="v";
                            if(state.Seasons is { } list)list.Clear();
                            if(state.Captures is HashSet<int> set)set.RemoveWhere(x=>x<0);
                        }
                    }
                    class Intersection { void Edit(LibraryState state)=>state.Captures.IntersectWith([1]); }
                    class Difference { void Edit(LibraryState state)=>state.Captures.SymmetricExceptWith([1]); }
                    """);
                break;
            case "aliases":
                scan.Add("src/Presentation/HistoryQuery.cs","namespace AnimeDesk; class HistoryQuery { void Drop(LibraryState data){var rows=data.History;rows.Clear();} }");
                scan.Add("src/Settings/Panel.cs","""
                    using System.Collections.Generic;
                    namespace AnimeDesk;
                    class Panel {
                        void Edit(LibraryState state,Season season,Episode episode,Settings prefs){
                            var data=state;
                            var history=data.History!;
                            IList<int> second=history;
                            second.Clear();
                            var seasons=data.Seasons;
                            seasons.Remove(season);
                            List<Episode> episodes;
                            episodes=season.Episodes;
                            episodes.Add(episode);
                            var files=episode.Files;
                            var cuts=files;
                            cuts[0]=42;
                            var filters=prefs.Filters;
                            filters["key"]="changed";
                        }
                    }
                    """);
                break;
            case "transaction":
                scan.Add("src/Library/MediaChanges.cs","namespace AnimeDesk; class MediaChanges { public void Add<T>(System.Collections.Generic.List<T> list,T value)=>list.Add(value); }");
                scan.Add("src/Library/Foreign.cs","namespace AnimeDesk; class Foreign { void Write(MediaChanges changes,Episode ep)=>changes.Add(ep.Files,4); }");
                break;
            case "safe-collections":
                scan.Add("src/Library/Store.cs","namespace AnimeDesk; class Store { void Load(LibraryState data,Season s)=>data.Seasons.Add(s); }");
                scan.Add("src/Library/Draft.cs","namespace AnimeDesk; class Draft { Season Make()=>new Season { Episodes=[new Episode { Files=[1] }] }; }");
                scan.Add("src/Library/MediaChanges.cs","namespace AnimeDesk; class MediaChanges { public void Add<T>(System.Collections.Generic.List<T> list,T value)=>list.Add(value); }");
                scan.Add("src/Library/EpisodeAssignment.cs","namespace AnimeDesk; class EpisodeAssignment { void Move(MediaChanges changes,Episode ep)=>changes.Add(ep.Files,4); }");
                scan.Add("src/Presentation/ShelfPreferences.cs","namespace AnimeDesk; class ShelfPreferences { void Reset(Settings prefs)=>prefs.Filters.Clear(); }");
                scan.Add("src/Presentation/HistoryQuery.cs","""
                    using System.Linq;
                    namespace AnimeDesk;
                    class Read {
                        void Inspect(LibraryState state){
                            var rows=state.History;
                            _=rows?[0];
                            if(state.Seasons is { } seasons){seasons=[];seasons.Clear();}
                            var copy=rows.ToList();
                            copy.Clear();
                            var local=state.Seasons;
                            local=local.ToList();
                            local.RemoveAt(0);
                            var files=state.Seasons[0].Episodes[0].Files;
                            var first=files[0];
                            files.ToList().Add(first);
                        }
                    }
                    """);
                break;
            case "ownership":
                scan.Add("src/Playback/CaptureExport.cs","namespace AnimeDesk; static class CaptureExport { public static void Copy(){} }");
                scan.Add("src/Playback/PlayerCaptureUi.cs","namespace AnimeDesk; class PlayerCaptureUi { void Save()=>CaptureExport.Copy(); }");
                scan.Add("src/Gallery/GalleryView.cs","namespace AnimeDesk; class GalleryView { void Save()=>CaptureExport.Copy(); }");
                scan.Add("src/Models.cs","""
                    namespace AnimeDesk;
                    class MediaFile { public int Position {get;set;} }
                    class WatchSession { public int Seconds {get;set;} }
                    class Capture { public bool Favorite {get;set;} }
                    class LibraryState {
                        public System.Collections.Generic.List<WatchSession> History {get;}=new();
                        public System.Collections.Generic.List<Capture> Captures {get;}=new();
                    }
                    """);
                scan.Add("src/Library/Watch.cs","""
                    namespace AnimeDesk;
                    class Watch {
                        public static void Update(MediaFile file,LibraryState library,WatchSession session) {
                            file.Position=1; library.History.Add(session); session.Seconds++;
                        }
                    }
                    """);
                scan.Add("src/Library/Store.cs","namespace AnimeDesk; class Store { public void SavePlayback(){} }");
                scan.Add("src/PlaybackHost/WatchRecorder.cs","namespace AnimeDesk; class WatchRecorder(System.Action save) { void Record(MediaFile f,LibraryState s,WatchSession h)=>Watch.Update(f,s,h); }");
                scan.Add("src/PlaybackLaunch.cs","""
                    namespace AnimeDesk;
                    class Shell {
                        WatchRecorder Create(Store store)=>new(store.SavePlayback);
                        GalleryArchive Gallery(LibraryState state)=>new(state.Captures);
                    }
                    """);
                scan.Add("src/Gallery/GalleryArchive.cs","namespace AnimeDesk; class GalleryArchive(System.Collections.Generic.List<Capture> records) { void Toggle(Capture c)=>c.Favorite=!c.Favorite; }");
                scan.Add("src/Presentation/HistoryQuery.cs","""
                    namespace AnimeDesk;
                    class HistoryQuery {
                        int Read(MediaFile f,LibraryState s) {
                            var copy=new System.Collections.Generic.List<WatchSession>(s.History);
                            copy.Clear();
                            return f.Position+s.History[0].Seconds;
                        }
                    }
                    """);
                break;
            case "partial-role":
                scan.Add("src/Library/Store.cs","namespace AnimeDesk; partial class Store {}");
                scan.Add("src/Library/Another.cs","namespace AnimeDesk; partial class Store { void Save(){} }");
                break;
            case "shell-part":
                scan.Add("src/Shell.cs","namespace AnimeDesk; partial class Shell {}");
                scan.Add("src/TrayIcon.cs","namespace AnimeDesk; partial class Shell { void NewRule(){} }");
                break;
            case "shell-query":
                scan.Add("src/Models.cs","namespace AnimeDesk; class LibraryState { public int[] History {get;}=[]; public int[] Captures {get;}=[]; }");
                scan.Add("src/Collection.cs","namespace AnimeDesk; class Shell { int Count(LibraryState s)=>s.History.Length+s.Captures.Length; }");
                break;
            case "writes":
                scan.Add("src/Models.cs","""
                    namespace AnimeDesk;
                    class MediaFile { public int Position {get;set;} }
                    class WatchSession { public int Seconds {get;set;} }
                    class Capture { public bool Favorite {get;set;} }
                    class Season { public string Name {get;set;}=""; }
                    class LibraryState {
                        public System.Collections.Generic.List<WatchSession> History {get;}=new();
                        public System.Collections.Generic.List<Capture> Captures {get;}=new();
                    }
                    """);
                scan.Add("src/Library/Watch.cs","namespace AnimeDesk; static class Watch { public static void Update(){} }");
                scan.Add("src/Presentation/HistoryQuery.cs","""
                    using static AnimeDesk.Watch;
                    namespace AnimeDesk;
                    class HistoryQuery {
                        void Mutate(MediaFile f,LibraryState s,WatchSession h,Capture c,Season season) {
                            (f.Position,c.Favorite)=(4,true);
                            h.Seconds++;
                            s.History.Clear();
                            s.Captures[0]=c;
                            season.Name="wrong layer";
                            Update();
                        }
                    }
                    """);
                break;
            case "indirect":
                scan.Add("src/Presentation/ShelfQuery.cs","class Shelf { public View Build()=>new(); } class Item {}");
                scan.Add("src/Gallery/GalleryView.cs","class View { public Shot Find()=>new(); }");
                scan.Add("src/Gallery/GalleryArchive.cs","class Shot { public Item Resolve()=>new(); }");
                break;
            case "export-direction":
                scan.Add("src/Playback/CaptureExport.cs","namespace AnimeDesk; class CaptureExport { MediaFile Read()=>new(); }");
                scan.Add("src/Models.cs","namespace AnimeDesk; class MediaFile {}");
                scan.Add("src/Shell.cs","namespace AnimeDesk; class Shell { CaptureExport Export()=>new(); }");
                scan.Add("src/Playback/PlayerWindow.cs","namespace AnimeDesk; class PlayerWindow { CaptureExport Export()=>new(); }");
                break;
            case "metadata":
                scan.Add("src/Models.cs","namespace AnimeDesk; class Season { public int BangumiId {get;set;} }");
                scan.Add("src/Metadata/MetadataWriter.cs","namespace AnimeDesk; class MetadataWriter { public void Merge(Season s)=>s.BangumiId=1; }");
                scan.Add("src/Metadata/Matching/ManualMatch.cs","namespace AnimeDesk; class ManualMatch { void Save(MetadataWriter writer,Season s)=>writer.Merge(s); }");
                scan.Add("src/Metadata/Discovery/Board.cs","namespace AnimeDesk; class Board { int Id(Season s)=>s.BangumiId; }");
                scan.Add("src/Metadata/Match.cs","namespace AnimeDesk; class MatchDialog(ManualMatch session) {}");
                scan.Add("src/Metadata/Discovery.cs","namespace AnimeDesk; class DiscoveryPage(Board board) {}");
                break;
            case "metadata-direction":
                scan.Add("src/Models.cs","namespace AnimeDesk; class Season { public string Name {get;set;} public int BangumiId {get;set;} }");
                scan.Add("src/Metadata/MetadataWriter.cs","namespace AnimeDesk; class MetadataWriter { public void Merge(){} }");
                scan.Add("src/Metadata/MetadataJobs.cs","namespace AnimeDesk; class MetadataJobs { public void Cancel(){} }");
                scan.Add("src/Metadata/Match.cs","namespace AnimeDesk; class MatchDialog { void Bypass(MetadataWriter w,MetadataJobs jobs){w.Merge();jobs.Cancel();} }");
                scan.Add("src/Metadata/Discovery/Board.cs","namespace AnimeDesk; class Board { void Edit(Season s,MetadataJobs jobs){s.Name=string.Empty;jobs.Cancel();} }");
                scan.Add("src/Metadata/Matching/Search.cs","namespace AnimeDesk; class Search(MatchDialog ui,Board b) { void Bind(Season s)=>s.BangumiId=1; }");
                scan.Add("src/Metadata/Other.cs","namespace AnimeDesk; class Other(Search s) {}");
                scan.Add("src/Metadata/Future/Rule.cs","namespace AnimeDesk; class Rule {}");
                break;
            case "clock":
                scan.Add("src/Playback/PlayerState/PlaybackClock.cs","class PlaybackClock {}");
                scan.Add("src/Playback/PlayerState/PlaybackTimeline.cs","class PlaybackTimeline(PlaybackClock clock) {}");
                scan.Add("src/PlaybackHost/MiniTimeline.cs","class MiniTimeline(PlaybackClock clock) {}");
                break;
            case "clock-direction":
                scan.Add("src/Playback/PlayerState/PlaybackClock.cs","class PlaybackClock(PlaybackTimeline normal,MiniTimeline mini) {}");
                scan.Add("src/Playback/PlayerState/PlaybackTimeline.cs","class PlaybackTimeline {}");
                scan.Add("src/PlaybackHost/MiniTimeline.cs","class MiniTimeline(PlaybackTimeline normal) {}");
                break;
            case "capture":
                scan.Add("src/Playback/PlaybackContracts.cs","class PlayerCapture {}");
                scan.Add("src/Playback/Capture/Session.cs","class Session(Clock clock) { PlayerCapture Read()=>new(); }");
                scan.Add("src/Playback/PlayerState/Clock.cs","class Clock {}");
                scan.Add("src/Playback/PlayerState/Seek.cs","class Seek {}");
                scan.Add("src/Playback/FrameImage.cs","class FrameImage {}");
                scan.Add("src/Playback/PlaybackOverlay.xaml.cs","class PlaybackOverlay {}");
                scan.Add("src/Playback/PlayerCaptureUi.cs","class PlayerCaptureUi(Session session,PlaybackOverlay ui) { FrameImage Read()=>new(); }");
                scan.Add("src/Playback/PlayerWindow.cs","class PlayerWindow(PlayerCaptureUi ui,Session session,PlaybackOverlay overlay,Seek seek) {}");
                scan.Add("src/Playback/SeekPreview.cs","class SeekPreview { FrameImage Read()=>new(); }");
                break;
            case "player-part":
                scan.Add("src/Playback/PlayerWindow.cs","namespace AnimeDesk; partial class PlayerWindow {}");
                scan.Add("src/Playback/PlayerCaptureUi.cs","namespace AnimeDesk; partial class PlayerWindow {}");
                scan.Add("src/Playback/Future/Other.cs","class Other {}");
                break;
            case "capture-direction":
                scan.Add("src/Playback/PlayerWindow.cs","namespace AnimeDesk; class PlayerWindow {}");
                scan.Add("src/Playback/MpvClient.cs","namespace AnimeDesk; class MpvClient {}");
                scan.Add("src/Playback/PlayerCaptureUi.cs","namespace AnimeDesk; class PlayerCaptureUi(PlayerWindow window) {}");
                scan.Add("src/Playback/PlaybackOverlay.xaml.cs","namespace AnimeDesk; class PlaybackOverlay(PlayerCaptureUi ui) {}");
                scan.Add("src/Playback/FrameImage.cs","namespace AnimeDesk; class FrameImage(PlayerWindow window) {}");
                scan.Add("src/Playback/PlayerState/Seek.cs","namespace AnimeDesk; class Seek(PlayerWindow window) {}");
                scan.Add("src/Playback/SubtitleLanguage.cs","namespace AnimeDesk; class SubtitleLanguage {}");
                scan.Add("src/Library/Store.cs","namespace AnimeDesk; class Store { public void Save(){} }");
                scan.Add("src/Models.cs","namespace AnimeDesk; class MediaFile { public double Position {get;set;} }");
                scan.Add("src/Gallery/GalleryArchive.cs","namespace AnimeDesk; class GalleryArchive { public void Register(){} }");
                scan.Add("src/Playback/Capture/Session.cs","""
                    namespace AnimeDesk;
                    class Session(PlayerWindow window,PlayerCaptureUi ui,MpvClient decoder,SubtitleLanguage language) {
                        void Write(Store store)=>store.Save();
                        void Record(MediaFile file)=>file.Position=0;
                        void Register(GalleryArchive archive)=>archive.Register();
                    }
                    """);
                break;
            case "settings-direction":
                scan.Add("src/Settings/Panel.cs","namespace AnimeDesk; class Panel { Shell Open()=>new(); }");
                scan.Add("src/Shell.cs","namespace AnimeDesk; class Shell {}");
                break;
            case "write-owners":
                scan.Add("src/Models.cs","namespace AnimeDesk; class Capture {}");
                scan.Add("src/Library/Store.cs","namespace AnimeDesk; class Store { public void Backup(){} public void Save(){} public void SavePlayback(){} }");
                scan.Add("src/Gallery/GalleryArchive.cs","namespace AnimeDesk; class GalleryArchive { public void Register(Capture c){} }");
                scan.Add("src/Preferences.cs","""
                    namespace AnimeDesk;
                    class Shell {
                        void Bypass(Store store,GalleryArchive gallery,Capture c) {
                            System.Action backup=store.Backup;
                            store.Save();
                            gallery.Register(c);
                            store.SavePlayback();
                        }
                    }
                    """);
                scan.Add("src/Library/SeasonEdits.cs","namespace AnimeDesk; class SeasonEdits { public void Rate(){} }");
                scan.Add("src/Presentation/SeasonDetail.cs","namespace AnimeDesk; class Detail { void Mutate(SeasonEdits edits)=>edits.Rate(); }");
                break;
            case "clean":
                scan.Add("src/Library/Outer.cs","partial class Outer { public class Inner {} public void Use(Inner n,Leaf leaf){} }");
                scan.Add("src/Library/Outer.g.cs","partial class Outer { public void Also(Outer self){} }");
                scan.Add("Generated.cs","partial class Leaf { public Outer? GeneratedOnly; }",true);
                scan.Add("src/Library/Leaf.cs","""
                    using Unused=System.Collections.Generic.List<Outer.Inner>;
                    using Self=System.Collections.Generic.List<Leaf>;
                    partial class Leaf { const string Label="Outer.Inner"; /* Outer */ public Self Children { get; }=new(); }
                    """);
                break;
            case "generic":
            case "alias":
            case "nested":
            case "pointer":
                scan.Add("src/Library/Branch.cs",name switch{
                    "generic"=>"class Branch { public System.Collections.Generic.List<Leaf> Nodes { get; }=new(); }",
                    "alias"=>"""
                        using Children=System.Collections.Generic.List<Leaf>;
                        class Branch { public Children Nodes { get; }=new(); }
                        """,
                    "nested"=>"""
                        using Children=Container<System.Collections.Generic.List<(int,Leaf[,])>>.Inner[];
                        class Branch { public Children Nodes { get; }=[]; }
                        class Container<T> { public class Inner {} }
                        """,
                    _=>"""
                        using unsafe Factory=delegate*<int*,Leaf>;
                        unsafe class Branch { public Factory Get { get; set; } }
                        """
                });
                scan.Add("src/Library/Leaf.cs","class Leaf { public Branch? Parent { get; set; } }");
                break;
            case "partial":
                scan.Add("src/Library/First.cs","partial class Outer { public class Inner {} } class Leaf { public Outer.Inner Get()=>new(); }");
                scan.Add("src/Library/Partial.cs","partial class Outer { public void Use(Leaf leaf){} }");
                break;
            case "modules":
                // No type cycle. These distinct pairs form a module cycle.
                scan.Add("src/Library/Dependency.cs","class Scan { public void Use(Window w){} } class Model {}");
                scan.Add("src/Ui.cs","class Window {} class View { public void Use(Model m){} }");
                break;
            case "direction":
                scan.Add("src/Library/Dependency.cs","class Scan { public void Use(Window w){} }");
                scan.Add("src/Ui.cs","class Window {}");
                break;
            case "unknown":
                scan.Add("src/Future/Rule.cs","class Unowned {}");
                break;
            case "engine":
                scan.Add("src/Playback/MpvClient.cs","namespace AnimeDesk; class MpvClient {}");
                scan.Add("src/PlaybackLaunch.cs","namespace AnimeDesk; class Shell { public void Start(MpvClient p){} }");
                break;
            case "engine-alias":
                scan.Add("src/Playback/MpvClient.cs","namespace AnimeDesk; class MpvClient {}");
                scan.Add("src/PlaybackLaunch.cs","""
                    using Engines=System.Collections.Generic.List<AnimeDesk.MpvClient>;
                    namespace AnimeDesk; class Shell { public Engines Clients { get; }=new(); }
                    """);
                break;
            case "direct-http":
                scan.Add("src/Library/Rule.cs","""
                    using System.Net.Http;
                    class Client { HttpClient Create()=>new(); }
                    class Invoker { HttpMessageInvoker Create()=>new(null); }
                    class Sockets { SocketsHttpHandler Create()=>new(); }
                    class Handler { HttpClientHandler Create()=>new(); }
                    """);
                break;
            case "safe-native-search":
                scan.Add("src/Library/Search.cs","""
                    using System.Runtime.InteropServices;
                    namespace AnimeDesk;
                    class SearchIndex {
                        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
                        [DllImport("icu.dll")] static extern void utrans_close(nint handle);
                    }
                    """);
                break;
            case "safe-mini-job":
                scan.Add("src/MiniSession.cs","""
                    using System.Runtime.InteropServices;
                    namespace AnimeDesk;
                    class MiniSession {
                        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
                        [DllImport("kernel32.dll",ExactSpelling=true)] static extern nint CreateJobObjectW(nint attributes,string name);
                        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
                        [DllImport("kernel32.dll",ExactSpelling=true)] static extern bool SetInformationJobObject(nint job,int kind,nint info,uint size);
                        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
                        [DllImport("kernel32.dll",ExactSpelling=true)] static extern bool AssignProcessToJobObject(nint job,nint process);
                        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
                        [DllImport("kernel32.dll",ExactSpelling=true)] static extern bool CloseHandle(nint handle);
                    }
                    """);
                break;
            case "forbidden-mini-kernel32":
                scan.Add("src/MiniSession.cs","""
                    using System.Runtime.InteropServices;
                    namespace AnimeDesk;
                    class MiniSession {
                        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
                        [DllImport("kernel32.dll",ExactSpelling=true)] static extern nint OpenProcess(uint access,bool inherit,uint id);
                        [DllImport("kernel32.dll",ExactSpelling=true)] static extern bool CloseHandle(nint handle);
                    }
                    """);
                break;
            case "native-search-path":
                scan.Add("mini/MiniWindow.Native.cs","""
                    using System.Runtime.InteropServices;
                    class MiniWindow {
                        [DllImport("shcore")] static extern int GetDpiForMonitor();
                    }
                    """);
                break;
            case "interop":
                scan.Add("src/PlaybackHost/Late.cs","""
                    using System.Runtime.InteropServices;
                    class Late {
                        const string Library="libmpv-"+"2.dll";
                        [DllImport(Library)] static extern int mpv_initialize();
                    }
                    """);
                break;
            default:throw new ArgumentException("Unknown architecture example");
        }
        return scan.Check("fixture",null);
    }
}
