using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Architecture;

internal static class Checks
{
    internal const string App="src/AnimeDesk.csproj", Mini="mini/YumeCream.Mini.csproj";

    // Only these two project edges are intentional. Linked-source tests,
    // especially the playback harnesses, must remain standalone.
    internal static string? ProjectViolation(string source,string target,bool buildOnly)=>
        (source,target,buildOnly) is (App,Mini,true) or ("tests/BackupChecks/BackupChecks.csproj",App,false)
            ?null:$"Forbidden project reference: {source} -> {target} ({(buildOnly?"build-only":"compile")})";

    // Every source contributes to ownership, including all parts of a partial
    // type. A new root file or new module must explicitly opt into a role.
    internal static string Module(string type,string file)
    {
        if(file.StartsWith("mini/"))return "mini";
        return file switch{
            "src/App.xaml.cs"=>"bootstrap",
            "src/Models.cs"=>"model",
            // A privileged partial may share a file with domain rules. Admit
            // only the intended declarations, never the entire containing file.
            "src/Library/Watch.cs" when type is "AnimeDesk.Season" or "AnimeDesk.WatchSession" or "AnimeDesk.Settings"
                or "AnimeDesk.DetachedVersion" or "AnimeDesk.Episode" or "AnimeDesk.MediaFile" or "AnimeDesk.Coverage"=>"model",
            "src/Library/SeasonSource.cs" when type is "AnimeDesk.SeasonSource" or "AnimeDesk.SeasonDecision" or "AnimeDesk.Season"=>"model",
            "src/Library/LibraryScanner.cs" when type=="AnimeDesk.FolderBinding"=>"model",
            "src/Library/BonusRepair.cs" or "src/Library/LibraryScanner.cs" or "src/Library/MediaPathClaims.cs"
                when type=="AnimeDesk.LibraryState"=>"model",
            "src/Metadata/BangumiClient.cs" or "src/Metadata/ImportMetadata.cs" or "src/Network/ProxyOptions.cs"
                when type=="AnimeDesk.Settings"=>"model",
            "src/Metadata/BangumiCatalog.cs" when type is "AnimeDesk.Season" or "AnimeDesk.Episode" or "AnimeDesk.BgmActor"
                or "AnimeDesk.BgmLink" or "AnimeDesk.BgmChapter" or "AnimeDesk.BangumiSnapshot"=>"model",
            "src/RestoreSafety.cs" or "src/Library/Store.cs" or "src/Library/StoreEdits.cs" or "src/Library/Backup.cs"
                or "src/Library/BonusRepair.cs" or "src/Library/Export.cs" or "src/Library/SetupNetwork.cs" when type=="AnimeDesk.Store"=>"storage",
            "src/Metadata/MetadataHub.cs" or "src/Metadata/MetadataVisuals.cs" or "src/Metadata/Discovery.cs"
                or "src/Metadata/FieldRestore.cs" or "src/Metadata/LibraryMetadata.cs" or "src/Metadata/Match.cs"
                or "src/Metadata/MetadataBatchDialog.cs" or "src/Metadata/NetworkSettings.cs"
                or "src/Metadata/SeasonInfoPage.cs" or "src/Metadata/SubjectDialog.cs"=>"metadata-ui",
            _ when file.StartsWith("src/Metadata/Matching/")=>"metadata-match",
            _ when file.StartsWith("src/Metadata/Discovery/")=>"metadata-discovery",
            _ when file.StartsWith("src/Library/")=>"library",
            _ when file.StartsWith("src/Metadata/")&&file.LastIndexOf('/')=="src/Metadata".Length=>"metadata",
            _ when file.StartsWith("src/Network/")=>"network",
            "src/MiniContracts.cs" or "src/Playback/PlaybackContracts.cs"=>"contracts",
            "src/Playback/SubtitleLanguage.cs" or "src/LocalPlayerCore.cs"=>"media",
            "src/Playback/CaptureExport.cs"=>"capture-export",
            "src/Playback/PlayerCaptureUi.cs"=>"capture-ui",
            "src/Playback/PlaybackOverlay.xaml.cs"=>"player-overlay",
            "src/Playback/FrameImage.cs"=>"frame-image",
            _ when file.StartsWith("src/Playback/Capture/")=>"capture",
            "src/Playback/PlayerState/PlaybackClock.cs"=>"playback-clock",
            _ when file.StartsWith("src/Playback/PlayerState/")=>"player-state",
            "src/SharpText.cs" or "src/SoftBorder.cs" or "src/TextRaster.cs" or "src/Design.cs" or "src/DialogFrame.cs"=>"design",
            "src/Ui.cs" or "src/ProfileImages.cs"=>"views",
            "src/AppProfile.cs"=>"environment",
            "src/MiSansDownload.cs" or "src/FontRetry.cs"=>"fonts",
            "src/Actions.cs" or "src/Collection.cs" or "src/Media.cs" or "src/MiniCoordinator.cs" or "src/MiniShortcuts.cs"
                or "src/Pages.cs" or "src/PlaybackLaunch.cs" or "src/Preferences.cs" or "src/SeasonReview.cs"
                or "src/GalleryHost.cs" or "src/Shell.cs" or "src/WindowFrame.cs"=>"application",
            "src/MiniPreferences.cs" or "src/MiniSession.cs" or "src/MiSansSetup.cs" or "src/TrayIcon.cs" or "src/FolderSchedule.cs"
                when type!="AnimeDesk.Shell"=>"application",
            "src/Presentation/ShelfQuery.cs" or "src/Presentation/HistoryQuery.cs"
                or "src/Presentation/HomeQuery.cs" or "src/Presentation/SeasonDetail.cs"=>"query",
            // No writable default. A new projection must explicitly opt into
            // the read-only query role or explain its editing responsibility.
            "src/Presentation/HomeRowSettings.cs" or "src/Presentation/NavigationState.cs"
                or "src/Presentation/PreferenceChange.cs" or "src/Presentation/ProfilePreferences.cs"
                or "src/Presentation/ReviewViewModel.cs" or "src/Presentation/ShelfPreferences.cs"=>"presentation",
            _ when file.StartsWith("src/Gallery/Core/")=>"gallery",
            _ when file.StartsWith("src/Gallery/Files/")=>"gallery-files",
            _ when file.StartsWith("src/Gallery/UI/")||file.StartsWith("src/Gallery/Visual/")=>"gallery-ui",
            "src/Gallery/GalleryView.cs"=>"gallery-ui",
            "src/Gallery/GalleryArchive.cs"=>"gallery",
            "src/Settings/WindowsStartup.cs"=>"startup",
            _ when file.StartsWith("src/Coordination/")=>"coordination",
            _ when file.StartsWith("src/Settings/")=>"settings-ui",
            _ when file.StartsWith("src/Fonts/")=>"fonts",
            _ when file.StartsWith("src/PlaybackHost/")=>"host",
            // A new playback submodule must not inherit renderer privileges.
            _ when file.StartsWith("src/Playback/")&&file.LastIndexOf('/')=="src/Playback".Length=>"player",
            _=>"unclassified"
        };
    }

    // Direct production dependencies only. Even a leaf must declare its role.
    // Each row is checked against the union of real app and mini compilations.
    internal static ModulePolicy Policy { get; }=new(new Dictionary<string,string[]>(StringComparer.Ordinal){
        {"bootstrap",["application","design","environment","views"]},
        {"application",["contracts","design","environment","fonts","host","library","media","metadata",
            "metadata-ui","model","player","presentation","storage","views","gallery","gallery-ui","gallery-files","query",
            "settings-ui","coordination"]},
        {"settings-ui",["design","views","environment","contracts","presentation","model","coordination","fonts","startup"]},
        {"startup",["environment"]},
        {"coordination",["storage","model","library"]},
        {"gallery-ui",["gallery","gallery-files","views","design","capture-export","model"]},
        {"gallery-files",["gallery","library","model"]},
        {"gallery",["library","model"]},
        {"query",["library","model"]},
        {"mini",["contracts","media","design","fonts"]},
        {"presentation",["model"]},
        {"library",["model"]},
        {"storage",["library","model"]},
        {"metadata-ui",["metadata-match","metadata-discovery","metadata","model","views","design"]},
        {"metadata-match",["metadata","model"]},
        {"metadata-discovery",["metadata","model"]},
        {"metadata",["library","model","network"]},
        {"host",["library","model","contracts","gallery","playback-clock"]},
        {"player",["contracts","media","design","capture","capture-ui","player-overlay","frame-image","player-state"]},
        {"capture-ui",["capture","player-overlay","frame-image","contracts","design","capture-export"]},
        {"capture",["contracts","player-state"]},
        {"player-state",["playback-clock"]},
        {"playback-clock",[]},
        {"player-overlay",["design"]},
        {"frame-image",[]},
        {"views",["design"]},
        {"design",["fonts"]},
        {"model",["network"]},
        {"fonts",["model","network"]},
        {"contracts",[]},
        {"environment",[]},
        {"capture-export",[]},
        {"media",[]},
        {"network",[]}
    });

    static string? GalleryFileAccess(string source,string owner,INamedTypeSymbol type,ISymbol target,SyntaxNode node)
    {
        if(source is not ("gallery" or "gallery-ui")&&owner!="AnimeDesk.Shell")return null;
        if(type.Name is not ("File" or "Directory" or "FileSystemInfo" or "FileInfo" or "DirectoryInfo" or "FileStream" or "StreamWriter")
            ||type.ContainingNamespace.ToDisplayString()!="System.IO")return null;
        // Pure queries may use Path, but never open files. The thumbnail cache
        // owns its own disposable files. Export is a separate reviewed adapter.
        if(source=="gallery")return "gallery file access";
        if(source=="gallery-ui"&&owner=="AnimeDesk.GalleryThumbnails")return null;
        bool writer=type.Name is "FileStream" or "StreamWriter"&&
            (node is ImplicitObjectCreationExpressionSyntax||
             node.FirstAncestorOrSelf<ObjectCreationExpressionSyntax>()?.Type.Span.Contains(node.Span)==true);
        bool change=target is IMethodSymbol&&(target.Name is "Copy" or "CopyTo" or "Move" or "MoveTo" or "Delete"
            or "Replace" or "Create" or "CreateDirectory" or "CreateText" or "Open" or "OpenWrite" or "OpenHandle"
            ||target.Name.StartsWith("Write",StringComparison.Ordinal)||target.Name.StartsWith("Append",StringComparison.Ordinal));
        if(!writer&&!change)return null;
        if(owner=="AnimeDesk.Shell"&&node.SyntaxTree.FilePath=="src/Actions.cs"){
            string? action=node.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText;
            if(action=="CopyArt"&&(type.Name=="FileStream"||target.Name=="CreateDirectory")||
                action=="DiscardNewImage"&&type.Name=="File"&&target.Name=="Delete")return null;
        }
        return "direct gallery file write";
    }

    // Symbol-derived, not text matching. A using alias, fully qualified
    // constructor, static import and target-typed new all see the same policy.
    internal static string? ForbiddenPlatform(string source,string owner,INamedTypeSymbol type,
        ISymbol target,SyntaxNode node,SemanticModel model)
    {
        string? assembly=type.ContainingAssembly?.Identity.Name;
        if(assembly is "YumeCream" or "YumeCream.Mini")return "other process assembly";
        if(GalleryFileAccess(source,owner,type,target,node) is {} access)return access;
        if(source is not ("metadata" or "fonts" or "network")&&assembly=="System.Net.Http"&&
            type.Name is "HttpClient" or "HttpMessageInvoker" or "SocketsHttpHandler" or "HttpClientHandler")
            return "direct HTTP";
        if(assembly=="Microsoft.Win32.Registry"){
            // Theme follows the user's existing system preference. Only the
            // startup adapter may open registry keys or change values.
            if(source=="startup"&&owner=="AnimeDesk.WindowsStartup")return null;
            if(owner=="AnimeDesk.Ui"&&type.Name=="Registry"&&(target is INamedTypeSymbol||target.Name=="GetValue"))return null;
            return "registry";
        }
        if(assembly is "Microsoft.Data.Sqlite" or "System.Data.SQLite"||assembly?.StartsWith("SQLitePCLRaw.")==true)
            return source=="storage"?null:"SQLite";
        if(assembly is "PresentationCore" or "PresentationFramework" or "WindowsBase" or "System.Xaml"
            or "System.Windows.Forms" or "System.Windows.Forms.Primitives" or "WindowsFormsIntegration"){
            if(source is "bootstrap" or "application" or "metadata-ui" or "views" or "design" or "environment"
                or "player" or "player-overlay" or "capture-ui" or "mini" or "gallery-ui" or "settings-ui")
                return null;
            // Both previews load a frozen image. The shared reader does not
            // need access to windows, controls or the system clipboard.
            if(source=="frame-image"&&(type.ToDisplayString() is "System.Windows.Media.Imaging.BitmapImage"
                or "System.Windows.Media.Imaging.BitmapCacheOption"||
                type.ToDisplayString()=="System.Windows.Freezable"&&target.Name=="Freeze"))return null;
            if(source=="fonts"&&node.SyntaxTree.FilePath.StartsWith("src/Fonts/"))return null;
            if(owner=="AnimeDesk.FontRetry"&&type.ToDisplayString() is
                "System.Windows.Threading.DispatcherTimer" or "System.Windows.Threading.DispatcherPriority")return null;
            // The transport adapter validates the decoded image before caching
            // it. Permit just its bitmap types, not controls or windows.
            if(owner=="AnimeDesk.BangumiClient"&&node.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.Text=="ValidateImage"
                &&(type.ContainingNamespace.ToDisplayString()=="System.Windows.Media.Imaging"||
                    type.ToDisplayString() is "System.Windows.Int32Rect" or "System.Windows.Media.PixelFormat"))return null;
            return "Windows UI";
        }
        if(type.Name=="NativeLibrary"&&type.ContainingNamespace.ToDisplayString()=="System.Runtime.InteropServices")
            return owner=="AnimeDesk.LocalPlayerCore"&&source=="media"?null:"native loader";
        if(type.Name=="Marshal"&&target.Name=="GetDelegateForFunctionPointer"&&
            type.ContainingNamespace.ToDisplayString()=="System.Runtime.InteropServices")return "native function";
        if(node is not AttributeSyntax attribute||
            type.ToDisplayString() is not ("System.Runtime.InteropServices.DllImportAttribute" or "System.Runtime.InteropServices.LibraryImportAttribute"))
            return null;
        var argument=attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression;
        string? library=argument==null?null:(model.GetConstantValue(argument).Value as string)?.ToLowerInvariant();
        bool allowed=library switch{
            "libmpv-2.dll"=>source=="player"&&owner=="AnimeDesk.MpvClient"||source=="mini"&&owner=="YumeCream.Mini.SilentVideo",
            "kernel32.dll"=>source=="media"&&owner=="AnimeDesk.LocalPlayerCore"||
                source=="application"&&owner=="AnimeDesk.MiniSession"&&node.SyntaxTree.FilePath=="src/MiniSession.cs"&&
                node.FirstAncestorOrSelf<MethodDeclarationSyntax>() is {} jobMethod&&
                model.GetDeclaredSymbol(jobMethod) is IMethodSymbol {Name:"CreateJobObjectW" or "SetInformationJobObject"
                    or "AssignProcessToJobObject" or "CloseHandle"} jobFunction&&
                jobFunction.GetDllImportData() is {ExactSpelling:true} data&&
                (data.EntryPointName==null||data.EntryPointName==jobFunction.Name),
            "shell32.dll"=>source=="gallery-files"&&owner=="AnimeDesk.GalleryRecycle"&&
                node.SyntaxTree.FilePath=="src/Gallery/Files/GalleryRecycle.cs"&&
                node.FirstAncestorOrSelf<MethodDeclarationSyntax>() is {} shellMethod&&
                model.GetDeclaredSymbol(shellMethod) is IMethodSymbol {Name:"SHCreateItemFromParsingName"} parse&&
                parse.GetDllImportData() is {EntryPointName:null or "SHCreateItemFromParsingName",ExactSpelling:true},
            "icu.dll"=>source=="library"&&owner=="AnimeDesk.SearchIndex",
            "dwmapi.dll"=>source=="mini"&&owner=="YumeCream.Mini.MiniWindow"&&
                node.SyntaxTree.FilePath=="mini/MiniWindow.Native.cs"&&
                node.FirstAncestorOrSelf<MethodDeclarationSyntax>() is {} method&&
                model.GetDeclaredSymbol(method) is IMethodSymbol {Name:"DwmSetWindowAttribute"} function&&
                function.GetDllImportData() is {EntryPointName:null or "DwmSetWindowAttribute",ExactSpelling:true},
            "user32" or "user32.dll" or "gdi32" or "gdi32.dll" or "shcore" or "shcore.dll"=>
                source is "application" or "design" or "player" or "mini",
            _=>false
        };
        if(!allowed)return "native import";
        if(library is "shell32.dll" or "icu.dll" or "dwmapi.dll" or "shcore" or "shcore.dll"||library=="kernel32.dll"&&source=="application"){
            if(node.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not {} declaration||
                model.GetDeclaredSymbol(declaration) is not IMethodSymbol import)return "unsafe native search path";
            var paths=import.GetAttributes().Concat(import.ContainingType.GetAttributes())
                .Concat(import.ContainingAssembly.GetAttributes()).FirstOrDefault(a=>
                    a.AttributeClass?.ToDisplayString()=="System.Runtime.InteropServices.DefaultDllImportSearchPathsAttribute");
            if(paths?.ConstructorArguments is not [{Value:(int)System.Runtime.InteropServices.DllImportSearchPath.System32}])
                return "unsafe native search path";
        }
        return null;
    }

    // Application composition may ask the verified loader to prepare the
    // player. Direct decoder access belongs only to each playback engine.
    internal static bool AllowsEngine(string source,string owner,string to,ISymbol symbol,SyntaxNode node)=>to switch{
        "AnimeDesk.MpvClient"=>source=="player",
        "YumeCream.Mini.SilentVideo"=>source=="mini",
        "AnimeDesk.LocalPlayerCore"=>source is "player" or "mini"||
            source=="application"&&owner=="AnimeDesk.Shell"&&node.SyntaxTree.FilePath is "src/PlaybackLaunch.cs" or "src/MiniCoordinator.cs"&&
            (symbol is INamedTypeSymbol||symbol.Name is "IsLoaded" or "LoadAsync"),
        _=>true
    };
}

// Validate the permissions themselves, including edges no caller uses yet.
// Keep this independent of the observed graph so broadening the policy alone
// cannot grant a future caller a reverse or unused dependency.
internal sealed class ModulePolicy(IReadOnlyDictionary<string,string[]> rules)
{
    internal bool Allows(string source,string target)=>
        rules.TryGetValue(source,out var targets)&&targets.Contains(target,StringComparer.Ordinal);

    internal List<string> Validate(IReadOnlySet<string> roles,IReadOnlySet<(string From,string To)> used)
    {
        var errors=new List<string>();
        var permitted=new Graph();
        foreach(string role in roles.Except(rules.Keys).Order(StringComparer.Ordinal))
            errors.Add($"Missing module policy for {role}. Register leaf modules with an empty list.");
        foreach(var (from,targets) in rules){
            if(!roles.Contains(from))errors.Add($"No production source for module {from}");
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(string to in targets){
                if(!rules.ContainsKey(to))errors.Add($"Unknown module target {from} -> {to}");
                if(!seen.Add(to))errors.Add($"Duplicate module permission {from} -> {to}");
                if(!used.Contains((from,to)))errors.Add($"Unused module permission {from} -> {to}. Remove it from Checks.cs.");
                permitted.Add(from,to,"Checks.cs");
            }
        }
        errors.AddRange(permitted.Cycles("module policy"));
        return errors;
    }
}
