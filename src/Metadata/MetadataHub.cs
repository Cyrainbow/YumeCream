using System.Net.Http;
using System.Windows;
using System.Windows.Threading;

namespace AnimeDesk;

// WPF lifetime, dialogs and page composition only. Work is serialized by
// MetadataJobs, permissions by NetworkSettingsViewModel and writes by MetadataWriter.
public sealed partial class MetadataHub : IDisposable
{
    readonly Window owner;
    readonly LibraryState state;
    readonly string root;
    readonly Action refresh;
    readonly Action<Season> open;
    readonly Action<string> toast;
    readonly BangumiClient api;
    readonly BangumiCatalog catalog;
    readonly ProfileImages images;
    readonly MetadataJobs jobs;
    readonly MetadataWriter writer;
    readonly NetworkSettingsViewModel network;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromHours(1) };
    Settings P=>state.Prefs;

    public Action? OpenNetworkSettings {get;set;}
    public Action<string>? DesktopNotify {get=>jobs.DesktopNotify;set=>jobs.DesktopNotify=value;}
    public Action<Season>? SaveSeason {get=>writer.SaveSeason;set=>writer.SaveSeason=value;}
    public Func<bool,CancellationToken,Task>? BackupBeforeChanges {
        get=>jobs.Runner.BackupBeforeChanges;set=>jobs.Runner.BackupBeforeChanges=value;
    }
    internal Action? SavePreferences {get=>writer.SavePreferences;set=>writer.SavePreferences=value;}
    internal Action? RefreshLibrary {get=>jobs.RefreshLibrary;set=>jobs.RefreshLibrary=value;}
    internal Action<Season>? CoverChanged {get=>writer.CoverChanged;set=>writer.CoverChanged=value;}
    internal Action<string,Action>? ImportRetry {get=>jobs.ImportRetry;set=>jobs.ImportRetry=value;}
    internal Action? ConnectionChanged {get=>network.ConnectionChanged;set=>network.ConnectionChanged=value;}
    internal bool Busy=>jobs.Busy;
    internal bool OfferImport=>jobs.OfferImport;
    internal string Activity=>jobs.Activity;
    internal bool CoolingDown=>jobs.CoolingDown;
#if VERIFY
    internal bool EnableImportTests {get;set;}
#else
    internal bool EnableImportTests=>false;
#endif

    public MetadataHub(Window owner,LibraryState state,string root,Action save,
        Action refresh,Action<Season> open,Action<string> toast)
        :this(owner,state,root,save,refresh,open,toast,null){}

    internal MetadataHub(Window owner,LibraryState state,string root,Action save,Action refresh,
        Action<Season> open,Action<string> toast,Func<HttpMessageHandler>? transport)
    {
        this.owner=owner;this.state=state;this.root=root;
        this.refresh=refresh;this.open=open;this.toast=toast;
        api=new(root,P,transport);
        catalog=new(api,root);
        images=new(root);
        writer=new(state,root,save);
        jobs=new(state,root,api,catalog,writer,refresh,toast);
        network=new(state,root,writer.Preferences,jobs.Cancel,jobs.SetStatus);
        timer.Tick+=(_,_)=>_=jobs.UpdateAsync();
    }

    public void Cancel()=>jobs.Cancel();
    public void Dispose(){timer.Stop();jobs.Dispose();}
    internal bool ChooseImportMode(int mode)=>jobs.ChooseImportMode(mode);
    public Task OnImportedAsync(List<Season> all,bool invite=false)=>jobs.OnImportedAsync(all,invite);
    public Task OnStartupAsync()
    {
        timer.Start();
        return jobs.UpdateAsync();
    }
}
