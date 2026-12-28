using System.Net.Http;
using System.Windows;
using System.Windows.Threading;

namespace AnimeDesk;

// WPF lifetime, dialogs and page composition only. Work is serialized by
// MetadataJobs, permissions by NetworkSettingsViewModel and writes by MetadataWriter.
public sealed class MetadataHub : IDisposable
{
    readonly LibraryState state;
    readonly string root;
    readonly BangumiClient api;
    readonly BangumiCatalog catalog;
    readonly MatchDialog match;
    readonly SubjectDialog subject;
    readonly FieldRestoreDialog fields;
    readonly LibraryMetadata library;
    readonly DiscoveryPage discovery;
    readonly NetworkSettingsPage settings;
    readonly SeasonInfoPage info;
    readonly MetadataJobs jobs;
    readonly MetadataWriter writer;
    readonly NetworkSettingsViewModel network;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromHours(1) };
    bool disposed;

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
        this.state=state;this.root=root;
        api=new(root,state.Prefs,transport);
        catalog=new(api,root);
        var images=new ProfileImages(root);
        writer=new(state,root,save);
        jobs=new(state,root,api,catalog,writer,refresh,toast);
        network=new(state,root,writer.Preferences,jobs.Cancel,jobs.SetStatus);
        void OpenNetwork()=>OpenNetworkSettings?.Invoke();
        var batch=new MetadataBatchDialog(owner,network,jobs,toast);
        match=new(owner,images,refresh,toast,OpenNetwork);
        subject=new(owner,state,images,writer,open);
        fields=new(owner,images,writer,refresh,toast);
        library=new(owner,network,jobs,batch,open,Match,OpenNetwork);
        settings=new(network,jobs,batch,Match);
        discovery=new(state,jobs,catalog,images,ShowSubject,OpenNetwork);
        info=new(images,open,ShowSubject,RestoreFields);
        timer.Tick+=Tick;
    }

    public void Match(Season season)=>match.Show(new(state,season,jobs,jobs.SearchMatches,catalog.LoadAsync,writer));
    public FrameworkElement Discovery(string query="")=>discovery.Build(query);
    public FrameworkElement NetworkSettings()=>settings.Build();
    public FrameworkElement Info(Season season,string tab="资料")=>
        info.Build(season,tab,new(state,season,jobs,(url,ct)=>api.PictureAsync(url,ct),(id,ct)=>catalog.LoadAsync(id,ct)));
    internal void ShowSubject(BangumiSnapshot data)=>subject.Show(data);
    internal void RestoreFields(Season season)=>fields.Show(new(season,root));
    internal void LibraryTools()=>library.LibraryTools();
    internal FrameworkElement LibraryNotice(double width)=>library.LibraryNotice(width);

    void Tick(object? sender,EventArgs e)=>_=jobs.UpdateAsync();
    public void Cancel()=>jobs.Cancel();
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        timer.Stop();
        timer.Tick-=Tick;
        jobs.Dispose();
    }

    internal bool ChooseImportMode(int mode)=>jobs.ChooseImportMode(mode);
    public Task OnImportedAsync(List<Season> all,bool invite=false)=>jobs.OnImportedAsync(all,invite);
    public Task OnStartupAsync()
    {
        if(disposed)return Task.CompletedTask;
        timer.Start();
        return jobs.UpdateAsync();
    }
}
