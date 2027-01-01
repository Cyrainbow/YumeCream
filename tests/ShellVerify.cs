using static AnimeDesk.PlaybackSelection;
using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using static AnimeDesk.Ui;

namespace AnimeDesk;
internal sealed partial class Shell
{
    sealed class PressProbe : Button { internal void Press(bool down) => IsPressed=down; }
    static IEnumerable<DependencyObject> Descendants(DependencyObject element)
    {
        yield return element;
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)
            foreach(var item in Descendants(VisualTreeHelper.GetChild(element,i)))yield return item;
    }
    void Png(string name, BitmapSource image)
    {
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
        using var output=File.Create(Local(name+".png"));encoder.Save(output);
    }
    async Task CheckPages(Season season,Action<string> report)
    {
        message.Visibility=Visibility.Collapsed;
        foreach(string skin in new[]{"浅灰","深灰"}){
            pref.Theme=skin;Palette(skin);
            int views=0;
            var contact=new DrawingVisual();
            using var drawing=contact.RenderOpen();
            async Task Check(string name)
            {
                await Task.Delay(225);
                UpdateLayout();
                var nodes=Descendants(stage).OfType<FrameworkElement>().Where(t=>t.IsVisible).ToArray();
                var labels=nodes.OfType<TextBlock>().Where(t=>!string.IsNullOrWhiteSpace(t.Text)).ToList();
                if(labels.Any(t=>t.FontFamily!=Design.Font && t.FontFamily!=Design.Icons &&
                        t.FontFamily.Source!=Design.Font.Source && t.FontFamily.Source!=Design.Icons.Source))
                    throw new Exception("Unstyled text in "+name+": "+string.Join(",",labels.Where(t=>t.FontFamily.Source!=Design.Font.Source&&t.FontFamily.Source!=Design.Icons.Source).Select(t=>t.Text)));
                if(nodes.OfType<Border>().Any(b=>b is not SoftBorder && b.CornerRadius.TopLeft>0))
                    throw new Exception("Ordinary corner in "+name);
                foreach(var b in nodes.OfType<Button>())
                    if(b.Template?.FindName("Pressed",b) is not SoftBorder)
                        throw new Exception("Ordinary button in "+name);
                // Keep machine-specific paths out of the review images. Only the
                // test view is redacted, never the library or the settings.
                var tmp=Path.GetFullPath(Path.Combine(profile.Root,".."));
                var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                foreach(var label in nodes.OfType<SharpText>())
                    if(label.Text.Contains(tmp,StringComparison.OrdinalIgnoreCase) || label.Text.Contains(home,StringComparison.OrdinalIgnoreCase))
                        label.Text=label.Text.Replace(tmp,"%TEST%",StringComparison.OrdinalIgnoreCase)
                            .Replace(home,"%USERPROFILE%",StringComparison.OrdinalIgnoreCase);
                UpdateLayout();
                var frame=new RenderTargetBitmap((int)stage.ActualWidth,(int)stage.ActualHeight,96,96,PixelFormats.Pbgra32);
                frame.Render(stage);Png(skin+"-"+name,frame);
                drawing.DrawImage(frame,new Rect(views%4*376,views/4*236,369,228));
                report($"UI {skin} {name} text={labels.Count} controls={nodes.OfType<Button>().Count()} {GlyphAudit.Check(stage,name)}");
                views++;
            }
            foreach(var title in new[]{"首页","番剧库","收藏","发现","历史","统计"}){
                Navigate(title);await Check(title);
            }
            foreach(var title in new[]{"常规","外观与首页","媒体库","播放与字幕","网络与资料","数据与备份","关于"}){
                settingsTab=title;Navigate("设置");await Check(title);
            }
            foreach(var title in new[]{"剧集","资料","我的评价","我的截图"}){
                OpenDetail(season);tab=title;Render();await Check(title);
            }
            drawing.Close();
            var overview=new RenderTargetBitmap(1504,1180,96,96,PixelFormats.Pbgra32);
            overview.Render(contact);Png("overview-"+skin,overview);
            foreach(double scale in new[]{1d,1.25,1.50,2d}){
                var sample=Panel(Stack(Txt("播放与字幕",24,"Text",true),Txt("切换字幕、音轨与倍速",15,"Muted").Pad(0,5,0,12),
                    Field("搜索番剧").Pad(0,0,0,12),Row(Btn("继续观看",()=>{},"\uE768","primary"),Btn("查看详情",()=>{}).Pad(10,0,0,0))),20,24,"Raised");
                Design.Apply(sample);
                VisualTreeHelper.SetRootDpi(sample,new DpiScale(scale,scale));
                var size=new Size(376,236);sample.Measure(size);sample.Arrange(new Rect(size));sample.UpdateLayout();
                var bm=new RenderTargetBitmap((int)(size.Width*scale),(int)(size.Height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
                bm.Render(sample);Png("dpi-"+skin+"-"+(int)(scale*100),bm);
            }
        }
        var probe=new PressProbe{Style=(Style)Application.Current.FindResource("ActionButton"),Content="首页",Width=120,Height=42,Background=Brushes.Transparent};
        foreground.Children.Add(probe);UpdateLayout();
        var press=(SoftBorder)probe.Template.FindName("Pressed",probe);
        probe.Press(true);await Task.Delay(145);
        if(press.Opacity<.95 || ((SolidColorBrush)press.Background).Color.A>16)throw new Exception("unexpected pressed feedback");
        probe.Press(false);await Task.Delay(220);
        if(press.Opacity>.02)throw new Exception("pressed feedback stuck");
        foreground.Children.Remove(probe);
        report("PASS 34 themed views, 8 DPI renders and press/release");
    }

    async Task CheckPageMotion(Season season,Action<string> report)
    {
        bool enabled=SystemParameters.ClientAreaAnimation;
        ScrollViewer Current()=>(ScrollViewer)pageHost.Content;
        static void Check(bool ok,string tag){if(!ok)throw new InvalidOperationException(tag);}
        async Task Sample(string name,bool section=false)
        {
            UpdateLayout();
            var scroll=Current();
            var panel=(FrameworkElement)scroll.Content;
            UIElement target=section?((StackPanel)panel).Children[^1]:pageHost;
            var anchor=panel.TranslatePoint(new Point(),stage);
            var first=target.Opacity;
            double last=first;
            int samples=0;
            var timer=Stopwatch.StartNew();
            do{
                Check(panel.TranslatePoint(new Point(),stage)==anchor &&
                    pageHost.RenderTransform.Value.IsIdentity && scroll.RenderTransform.Value.IsIdentity &&
                    target.RenderTransform.Value.IsIdentity,"page moved during "+name);
                Check(target.Opacity>=last-.0001 && target.Opacity<=1 && target.Opacity>=.81 &&
                    (!section||pageHost.Opacity==1),$"brightness reversed or header faded during {name}: {last} -> {target.Opacity}, host={pageHost.Opacity}");
                last=target.Opacity;
                samples++;
                if(timer.ElapsedMilliseconds>=250)break;
                await Task.Delay(12);
            }while(true);
            Check(last==1 && (enabled?first<1:first==1),"fade did not settle in "+name);
            report($"OK stationary {name}, samples={samples}, opacity={first:F3} to {last:F3}");
        }
        await Task.Delay(240);
        Navigate("设置");await Sample("settings");
        settingsTab="关于";Render();await Sample("settings section",true);
        OpenDetail(season);await Sample("detail");
        tab="资料";Render();await Sample("detail section",true);
        Back();await Sample("back");
        Navigate("统计");await Task.Delay(55);
        var brightness=pageHost.Opacity;
        Navigate("历史");Navigate("收藏");Render(true);UpdateLayout();
        Check(page=="收藏" && pageHost.Opacity>=brightness-.0001,"fast navigation restarted the fade");
        await Task.Delay(250);
        Check(pageHost.Opacity==1 && page=="收藏" && selectedRail==page,"wrong final page");
        settingsTab="常规";Navigate(Library);await Task.Delay(240);
        report("OK rapid navigation and in-place refresh");
    }

    async Task CheckGallery(Season season,Action<bool,string> require)
    {
        async Task ChooseShot(string option)
        {
            // Starring rebuilds the page. Dispatch input only after WPF has
            // attached the replacement tile and delivered its Loaded event.
            await Dispatcher.Yield(DispatcherPriority.Background);
            UpdateLayout();
            var menu=Descendants(pageHost).OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="截图选项");
            require(menu.IsLoaded&&menu.IsVisible&&menu.IsEnabled,"live screenshot command "+option);
            menu.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100&&DialogFrame.GetFlyout(this)==null;i++)await Task.Delay(15);
            var flyout=DialogFrame.GetFlyout(this)??throw new Exception("missing screenshot flyout");
            flyout.UpdateLayout();
            var button=Descendants(flyout).OfType<Button>().Single(b=>AutomationProperties.GetName(b)==option);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            require(DialogFrame.GetFlyout(this)==null,"gallery selection closes flyout");
        }

        var shot=state.Captures.Single();
        var file=season.Episodes.Single(e=>e.Id==shot.EpisodeId).Files.Single(f=>f.Id==shot.FileId);
        var history=state.History.Count;
        var position=file.Position;
        await ChooseShot("取消收藏");
        require(!shot.Favorite,"gallery unstars player capture");
        await ChooseShot("收藏画面");
        using(var reader=new Store(profile.Root))
            require(shot.Favorite&&reader.Load().Captures.Single().Favorite,"gallery star survives independent SQLite read");

        // The shell fixture contains an anullsrc track. Replay privately to
        // check the real player's elapsed time without adding a watch session.
        var prior=pref.Private;
        try{
            pref.Private=true;
            await ChooseShot("回到这一刻");
            TimeSpan shown=default;
            for(int i=0;i<150;i++){
                await Task.Delay(40);
                var overlay=Application.Current.Windows.OfType<PlaybackOverlay>().SingleOrDefault();
                var clock=overlay?.Elapsed.Text.Split('/')[0].Trim();
                if(TimeSpan.TryParseExact(clock,@"mm\:ss",null,out shown)&&shown>TimeSpan.Zero)break;
            }
            require(player!=null&&shown>TimeSpan.Zero&&Math.Abs(shown.TotalSeconds-shot.Position)<1.5,
                "gallery replay opens at capture time");
        }finally{
            player?.Close();
            pref.Private=prior;Save();
        }
        require(player==null&&state.History.Count==history&&file.Position==position&&state.Captures.Single()==shot,
            "private gallery replay leaves watch history, screenshot and progress unchanged");
    }

    async Task CheckReviewRecovery(Action<bool,string> require)
    {
        static ParsedName Timeout(string path,out bool named)=>throw new System.Text.RegularExpressions.RegexMatchTimeoutException();
        foreach(bool editFirst in new[]{false,true}){
            var folder=Directory.CreateDirectory(Local("review-scan-"+editFirst)).FullName;
            var clip=Path.Combine(folder,$"Review{(editFirst?"First":"Last")} S01E01.mkv");
            File.WriteAllText(clip,"review test");
            await new ImportSession(state,Save,parse:Timeout).Run([folder],false,null,false);
            var owner=state.Seasons.Single(s=>s.Episodes.Any(e=>e.Files.Any(f=>f.Path==clip)));
            OpenDetail(owner,"我的评价");
            var old=currentReview!.Value;
            if(editFirst)old.Editor.Text="保留本次输入";
            await Import([folder],auto:true);
            if(editFirst){
                require(detail==owner&&currentReview?.Editor==old.Editor&&owner.DraftActive&&owner.Draft==old.Editor.Text,
                    "an actual draft keeps its original review owner during recovery");
                Save();
                using var read=new Store(profile.Root);
                require(read.Load().Seasons.Single(s=>s.Id==owner.Id).Draft=="保留本次输入","edited review survives reopen");
                Back();
                continue;
            }
            require(!state.Seasons.Contains(owner),"unmodified temporary review was reconciled");
            // A queued input or click on the retiring surface must not be
            // acknowledged or redirected to the newly recognised season.
            old.Editor.Text="过期输入";
            SaveDelayedEdits();
            bool acknowledged=old.Status.Text.Contains("已保存");
            CommitReview(owner,old.Editor,old.Status);
            Favorite(owner);
            require(detail==null&&currentReview==null&&!acknowledged&&!old.Status.Text.Contains("已保存")&&
                !owner.Favorite&&!writes.Pending(owner),"retired review closes and rejects late edits and favorites");
            Save();
            using var reader=new Store(profile.Root);
            var live=reader.Load().Seasons.Single(s=>s.Episodes.Any(e=>e.Files.Any(f=>f.Path==clip)));
            require(live.Id!=owner.Id&&!live.DraftActive&&live.Review==""&&!live.Favorite,
                "late actions never leak to a recovered season after reopen");
        }
    }

    void CheckShelfRecovery(Season season,Action<bool,string> require)
    {
        var prior=(pref.Filters,season.Finished,season.Total);
        var extra=new Episode{Number=4,Files=[new MediaFile{Path="synthetic-extra.mkv"}]};
        bool HasCard()=>Descendants(pageHost).OfType<Button>().Any(b=>
            AutomationProperties.GetName(b).StartsWith(season.Name+"  ·"));
        try{
            pref.Filters=null!;
            Navigate(Library);UpdateLayout();
            require(HasCard(),"null filters display the library");
            pref.Filters=new(){["个人评分"]="oops",["公共评分"]="Infinity",["状态"]=season.Status,
                ["完结"]="unknown",["本地视频"]="unknown"};
            foreach(var view in new[]{Library,"收藏"}){
                Navigate(view);UpdateLayout();
                require(HasCard()&&Descendants(pageHost).OfType<Button>().Any(b=>AutomationProperties.GetName(b)=="筛选 · 1"),
                    "only one valid condition applied on "+view);
            }
            season.Finished=true;season.Total=3;
            season.Episodes.Add(extra);
            ApplyFilters(new(){["本地视频"]="缺集"});
            Navigate(Library);UpdateLayout();
            require(Pass(season)&&HasCard(),"shelf shows the gap despite extra regular episode");
            OpenDetail(season);UpdateLayout();
            require(Descendants(pageHost).OfType<SharpText>().Any(t=>t.Text.StartsWith("本地缺少")&&t.Text.Contains('3')),
                "episode tab lists the same missing number");
        }finally{
            season.Episodes.Remove(extra);
            (pref.Filters,season.Finished,season.Total)=prior;
        }
    }

    async Task CheckHistoryReplay(Episode episode,MediaFile file,Action<bool,string> require)
    {
        var prior=pref.Private;
        var stored=state.History.Single();
        var position=file.Position;
        var watched=stored.Seconds;
        var originalDefault=episode.PreferredFileId;
        var alternative=new MediaFile{Id=file.Id,Path="another-cut.mkv",Fingerprint="other"};
        Button Replay(){
            Navigate("历史");UpdateLayout();
            return Descendants(pageHost).OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="继续播放");
        }
        void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try{
            var stale=Replay();
            episode.Files.Add(alternative);
            int intent=navigation.Intent;
            Click(stale);
            require(player==null&&intent==navigation.Intent&&message.IsVisible,"new duplicate invalidates a rendered history action");
            episode.Files.Reverse();
            var ambiguous=Replay();
            intent=navigation.Intent;
            Click(ambiguous);
            require(player==null&&intent==navigation.Intent&&file.Position==position&&state.History.Single()==stored&&
                stored.Seconds==watched,"reversed duplicate stops before playback or recording");
            episode.Files.Reverse();
            alternative.Id=Guid.NewGuid().ToString("N");
            pref.Private=true;
            var valid=Replay();
            episode.PreferredFileId=alternative.Id;
            Click(valid);
            TimeSpan elapsed=default;
            for(int i=0;i<150;i++){
                await Task.Delay(40);
                var text=Application.Current.Windows.OfType<PlaybackOverlay>().SingleOrDefault()?.Elapsed.Text;
                if(TimeSpan.TryParseExact(text?.Split('/')[0].Trim(),@"mm\:ss",null,out elapsed)&&elapsed>TimeSpan.Zero)break;
            }
            require(player!=null&&elapsed>TimeSpan.Zero&&Math.Abs(elapsed.TotalSeconds-Math.Max(0,stored.Position-5))<1.6,
                "history opens the unique cut at minus five seconds even after a default change");
        }finally{
            episode.Files.Remove(alternative);
            episode.PreferredFileId=originalDefault;
            player?.Close();
            pref.Private=prior;Save();
        }
        require(file.Position==position&&state.History.Single()==stored&&stored.Seconds==watched,
            "private history replay preserves progress and watch time");
    }

    async Task Verify()
    {
        var log=Local("verify.log");
        void Print(string s)=>File.AppendAllText(log,s+"\n");
        void Require(bool ok,string tag){Print((ok?"OK ":"FAIL ")+tag);if(!ok)throw new Exception(tag);}
        async Task Shot(string name){
            await Task.Delay(250);UpdateLayout();
            var img=new RenderTargetBitmap((int)stage.ActualWidth,(int)stage.ActualHeight,96,96,PixelFormats.Pbgra32);
            img.Render(stage);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(img));
            using var output=File.Create(Local(name+".png"));encoder.Save(output);
        }
        try {
            Print("Starting PID "+Environment.ProcessId);
            if(state.Seasons.Count>0)
                Require(state.FullClaimChecks==1,$"unchanged library startup expected 1 full path check, got {state.FullClaimChecks}");
            Require(Title=="YumeCream" && Path.GetFileName(Environment.ProcessPath)=="YumeCream.exe","product and executable name");
            var profileTest=Local("installed-"+Guid.NewGuid().ToString("N"));
            var modern=Path.Combine(profileTest,"YumeCream");
            var legacy=Path.Combine(profileTest,"AnimeDesk");
            Require(AppProfile.InstalledRoot(profileTest)==modern,"fresh install uses YumeCream root");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy,"library.sqlite3"),"");
            Require(AppProfile.InstalledRoot(profileTest)==legacy,"existing install retains original database and lock");
            Directory.CreateDirectory(modern);
            File.WriteAllText(Path.Combine(modern,"library.sqlite3"),"");
            Require(AppProfile.InstalledRoot(profileTest)==modern,"existing YumeCream library has precedence");
            Width=1230;Height=760;
            if(Environment.GetCommandLineArgs().Contains("--checkpoint")){
                var sample=state.Seasons.Single(s=>s.Name=="潮声来信");
                var before=state.History.Count;
                var file=Best(sample.Episodes.First(e=>e.Number==1))!;
                var watch=Stopwatch.StartNew();
                Play(sample,sample.Episodes.First(e=>e.Number==1),null,0,true);
                await Task.Delay(6550);
                using var reader=new Store(profile.Root);
                var frozen=reader.Load();
                Require(frozen.History.Count==before+1 && frozen.History.Last().Position>3,"checkpoint before exit");
                Print("PASS CHECKPOINT");
                // Intentionally bypass normal WPF shutdown in this verification-only
                // subprocess. Exercise SQLite recovery in an isolated test directory.
                Environment.Exit(0);
            }
            if(Environment.GetCommandLineArgs().Contains("--recover")){
                var sample=state.Seasons.Single(s=>s.Name=="潮声来信");
                var pos=Best(sample.Episodes.First(e=>e.Number==1))!.Position;
                Require(state.History.Count==3 && sample.Manual && sample.Status=="看完" && Math.Abs(pos-state.History.Last().Position)<.01 && pos>3,"recovered checkpoint "+pos+"s");
                await CheckReviewRecovery(Require);
                // Only the disposable verification copy is touched. Force a
                // failed write and make sure the window survives for a retry.
                using var writer=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
                    DataSource=Local("library.sqlite3"),Pooling=false}.ToString());
                writer.Open();
                using var trigger=writer.CreateCommand();
                trigger.CommandText="CREATE TRIGGER test_no_write BEFORE INSERT ON records BEGIN SELECT RAISE(ABORT,'test failure'); END";
                trigger.ExecuteNonQuery();
                var originalName=sample.Name;
                var originalCover=sample.Cover;
                var firstRecord=state.History.First();
                var originalShot=Local(state.Captures.Single().Path);
                var originalPrivacy=pref.Private;
                var priorTags=sample.Tags;
                var priorLocks=sample.Locked;
                trigger.CommandText="CREATE TRIGGER test_no_remove BEFORE DELETE ON records BEGIN SELECT RAISE(ABORT,'test delete failure'); END";
                trigger.ExecuteNonQuery();
                SetPrivacy(!originalPrivacy);
                Require(pref.Private==originalPrivacy,"privacy switch rejects failed write");
                Navigate("历史");UpdateLayout();
                Require(!TryCommit(()=>archive.RemoveHistory(firstRecord))&&state.History.First()==firstRecord&&
                    page=="历史"&&message.Visibility==Visibility.Visible,"history failure leaves page and row intact");
                OpenDetail(sample);UpdateLayout();
                Require(!TryCommit(()=>archive.Edit(sample,SeasonDetails.Read(sample) with {Name="不应写入",Tags=["不应写入"]}))&&
                    detail==sample&&sample.Name==originalName&&sample.Tags==priorTags&&sample.Locked==priorLocks,"archive failure keeps detail owner");
                var newArt=CopyArt(originalShot,false)!;
                Require(!CommitImage(newArt,path=>archive.SetArtwork(sample,path,false))&&
                    !File.Exists(Local(newArt))&&File.Exists(originalShot)&&sample.Cover==originalCover,"failed cover only drops new copy");
                Require(!TryCommit(()=>archive.Delete(sample))&&detail==sample&&state.Seasons.Contains(sample)&&
                    state.History.First()==firstRecord&&state.Captures.Count==1,"delete failure keeps open detail and media records");
                trigger.CommandText="DROP TRIGGER test_no_remove";trigger.ExecuteNonQuery();
                var originalStar=gallery.ForSeason(sample.Id).Single();
                try{gallery.ToggleFavorite(originalStar);throw new Exception("saved a blocked gallery favorite");}
                catch(Microsoft.Data.Sqlite.SqliteException ex)when(ex.Message.Contains("test failure")){}
                Require(originalStar.Favorite&&state.Captures.Single().Favorite&&File.Exists(originalShot),
                    "gallery favorite rollback after SQLite interruption retains image");
                var favorite=sample.Favorite;
                bool StoredFavorite(){
                    using var reader=new Store(profile.Root);
                    return reader.Load().Seasons.Single(s=>s.Id==sample.Id).Favorite;
                }
                Require(StoredFavorite()==favorite,"favorite matches the checkpoint before fault injection");
                // The shell handles persistence errors. A stale toast from a
                // previous failed operation must not satisfy this check.
                var previousNotice=message.Child;
                Favorite(sample);
                Require(message.IsVisible&&message.Child!=previousNotice&&message.Child is SharpText notice&&
                    notice.Text.Contains("未能保存"),"failed favorite write reports the failure");
                Require(sample.Favorite==favorite&&StoredFavorite()==favorite,"failed favorite rolls back in memory and on disk");
                OpenDetail(sample,"我的评价");UpdateLayout();
                var reviewView=currentReview!.Value;
                var previousText=sample.Review;
                reviewView.Editor.Text="待重试的中文草稿";
                SaveDelayedEdits();
                Require(reviewView.Status.Text.Contains("尚未写入") && writes.Pending(sample),"failed autosave remains pending");
                CommitReview(sample,reviewView.Editor,reviewView.Status);
                Require(sample.Review==previousText && sample.DraftActive && sample.Draft==reviewView.Editor.Text,"failed final save keeps draft and last review");
                sample.Review="测试写入失败后重试";
                Close();
                Require(IsVisible&&!ending,"failed close leaves window open");
                Hide();
                forceQuit=true;
                Close();
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                Require(IsVisible&&IsLoaded&&!ending&&!forceQuit&&writes.Pending(sample)&&
                    currentReview?.Editor.Text==sample.Draft&&sample.DraftActive,
                    "failed tray exit restores a live window with the original unsaved draft");
                trigger.CommandText="DROP TRIGGER test_no_write";trigger.ExecuteNonQuery();
                Save();
                Require(reviewView.Status.Text.Contains("已保存"),"draft status follows successful retry");
                using(var verified=new Store(profile.Root)){
                    var durable=verified.Load();
                    var savedSeason=durable.Seasons.Single(s=>s.Id==sample.Id);
                    Require(savedSeason.Review==sample.Review,"save retry succeeds");
                    Require(savedSeason.Favorite==favorite,"unrelated save cannot commit failed favorite");
                    Require(durable.Captures.Single().Favorite,"unrelated save cannot commit failed gallery favorite");
                    Require(savedSeason.Name==originalName&&savedSeason.Cover==originalCover&&savedSeason.Tags.SequenceEqual(priorTags)&&
                        savedSeason.Locked.SetEquals(priorLocks)&&durable.Prefs.Private==originalPrivacy&&
                        durable.History.Any(h=>h.Id==firstRecord.Id)&&durable.Captures.Count==1&&File.Exists(originalShot),
                        "draft retry never serializes abandoned detail, artwork, history or privacy changes");
                }
                reviewView.Editor.Text="";
                Require(!gallery.ToggleFavorite(originalStar),"gallery favorite retry after recovery");
                using(var reopened=new Store(profile.Root))
                    Require(!reopened.Load().Captures.Single().Favorite&&File.Exists(originalShot),
                        "retried gallery favorite survives independent read");
                FlushEdits();
                OpenDetail(sample,"我的评价");UpdateLayout();
                using(var reader=new Store(profile.Root)){
                    var restoredDraft=reader.Load().Seasons.Single(x=>x.Id==sample.Id);
                    Require(restoredDraft.DraftActive && restoredDraft.Review!="" && currentReview!.Value.Editor.Text=="","blank draft survives reload without losing saved review");
                }
                var latest=currentReview!.Value;
                latest.Editor.Text="保存后的短评";
                CommitReview(sample,latest.Editor,latest.Status);
                Require(sample.Review==latest.Editor.Text && !sample.DraftActive && sample.Draft=="","finalize review clears draft");
                Favorite(sample);
                Require(sample.Favorite!=favorite&&StoredFavorite()==sample.Favorite,"explicit favorite retry persists exactly once");
                var finalGate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _=backups.Inspect(()=>{finalGate.Task.GetAwaiter().GetResult();return true;});
                try{
                    Close();
                    Require(IsVisible&&ending&&backups.Busy&&!IsEnabled,"close waits for disk worker");
                    Close();
                    Require(IsVisible&&draining,"second close cannot dispose a busy profile");
                    Print("PASS RECOVERY");
                }finally{finalGate.TrySetResult();}
                return;
            }
            if(state.Seasons.Count!=0){
                Require(pref.UiZoomPercent==125 && Design.Zoom==1.25 && Design.GetZoom(surface)==1.25,"saved zoom restored after restart");
                ChangeZoom(100);
                var resumed=state.Seasons.First(s=>s.Name=="潮声来信");
                var ep=Next(resumed)!;var f=Best(ep)!;
                Require(f.Position>5 && state.History.Count==1 && resumed.Manual && resumed.Status=="看完","restart state "+f.Position+"s");
                Require(resumed.Draft=="先存一段中文长评。\n重开后继续写。" && resumed.Rating==9 && resumed.Favorite && resumed.Collections.Count==2,"review draft, rating, favorite and collections");
                Require(state.Captures.Count==1 && state.Captures[0].Favorite && Picture(state.Captures[0].Path)!=null,"favorite player screenshot in library after restart");
                var saved=f.Position;
                // This is the first open in a fresh verification process. Change
                // the observed version in the same dispatcher turn as the click.
                Navigate("历史");UpdateLayout();
                var replay=Descendants(pageHost).OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="继续播放");
                Require(!LocalPlayerCore.IsLoaded,"history cold start uses lazy playback core");
                var originalFingerprint=f.Fingerprint;
                try{
                    replay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    f.Fingerprint="different-during-prepare";
                    var loaded=await LocalPlayerCore.LoadAsync();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Require(loaded.Loaded&&player==null&&f.Position==saved&&state.History.Count==1&&
                        message.Child is SharpText feedback&&feedback.Text.Contains("历史来源"),
                        "replaced history source during lazy load cancels with feedback and no writes");
                }finally{f.Fingerprint=originalFingerprint;}
                Play(resumed,silent:true);
                await Task.Delay(1750);
                player!.TogglePause();await Task.Delay(170);
                Require(Math.Abs(f.Position-(saved-5+1.5))<1.35,"resume with rewind at "+f.Position);
                player.Close();
                var pos=f.Position;var entries=state.History.Count;
                pref.Private=true;Play(resumed,silent:true);
                await Task.Delay(1600);player!.Close();pref.Private=false;
                Require(f.Position==pos&&state.History.Count==entries,"private play no updates");
                pref.AutoCalendar=pref.AutoDiscovery=pref.AutoMetadata=pref.NotifyAiring=true;
                pref.ProxyMode="自定义";pref.ProxyEndpoint="http://127.0.0.1:1";Save();
                var health=await Task.Run(db.CheckRecords);
                Require(health.Seasons==state.Seasons.Count&&health.History==entries,"read-only database check");
                var coverTest="changed-cover.png";
                File.Copy(Local(state.Captures[0].Path),Local(coverTest),true);
                Require(Picture(Path.GetFullPath(Local(coverTest)))==null&&Picture(@"..\outside.png")==null,
                    "reject rooted and escaping image paths");
                var beforeChange=Picture(coverTest);
                File.WriteAllText(Local(coverTest),"broken");
                Require(beforeChange!=null && Picture(coverTest)==null,"discard stale cover while previous image remains referenced");
                File.Copy(Local(state.Captures[0].Path),Local(coverTest),true);
                Require(Picture(coverTest)!=null,"read repaired cover");
                db.Backup(Local("checkpoint.zip")); Print(db.Preview(Local("checkpoint.zip")));
                using(var destination=new Store(Local("restored"))){
                    destination.Restore(Local("checkpoint.zip"));var copy=destination.Load();
                    Require(copy.Seasons.Find(x=>x.Id==resumed.Id)?.Draft==resumed.Draft && copy.History.Count==entries && File.Exists(Path.Combine(Local("restored"),copy.Captures.Single().Path)),"restore across directories");
                    Require(!copy.Prefs.AutoCalendar&&!copy.Prefs.AutoMetadata&&!copy.Prefs.AutoDiscovery&&!copy.Prefs.NotifyAiring&&!copy.Prefs.WatchFolders && copy.Prefs.ProxyEndpoint=="","no silent opt-in on restore");
                }
                Print("PASS RESTART");Close();return;
            }
            // Simulate a slow destination, then cancel the pending operation.
            var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var prior=backups.Inspect(()=>{gate.Task.GetAwaiter().GetResult();return true;});
            int changes=0;
            WithSnapshot(()=>changes++);
            await Task.Delay(450);
            Require(preparingChange && !pageHost.IsEnabled && captionLayer.IsEnabled &&
                message.IsVisible && message.Child is StackPanel && changes==0,"backup pending keeps window controls and cancellation available");
            var cancel=Descendants(message).OfType<Button>().Single();
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(100);
            Require(!preparingChange && changes==0 && pageHost.IsEnabled && !message.IsVisible &&
                backups.Busy,"cancel leaves data unchanged and restore still gated");
            gate.SetResult();
            await prior;
            try{await backups.Completion;}catch(OperationCanceledException){}
            // Exercise the actual ZIP writer, not just the simulated pending task.
            var cache=Directory.CreateDirectory(Local("cache"));
            var sampleAsset=Path.Combine(cache.FullName,Guid.NewGuid().ToString("N")+".img");
            using(var asset=new FileStream(sampleAsset,FileMode.CreateNew,FileAccess.Write))asset.SetLength(64L<<20);
            try{
                var timer=Stopwatch.StartNew();
                WithSnapshot(()=>changes++);
                await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Input);
                var inputMs=timer.Elapsed.TotalMilliseconds;
                Require(preparingChange && changes==0,"dispatcher accepts input while archiving 64 MiB");
                for(int i=0;i<600&&preparingChange;i++)await Task.Delay(16);
                Print($"Backup 64 MiB: input={inputMs:F1}ms total={timer.Elapsed.TotalMilliseconds:F1}ms");
                Require(!preparingChange && changes==1 && Directory.EnumerateFiles(Local("backups"),"*.zip").Any(),
                    "backup success applies a change exactly once");
            }finally{File.Delete(sampleAsset);}
            var resumeFile=new MediaFile{UpdatedUtc=DateTime.UtcNow,Duration=5400,Position=4100};
            var firstEp=new Episode{Number=1,Files=[resumeFile,new(){UpdatedUtc=DateTime.UtcNow.AddHours(-2),Position=90}]};
            firstEp.PreferredFileId=firstEp.Files[1].Id;
            var secondEp=new Episode{Number=2,Files=[new(){Pending=true}]};
            var sampleSeason=new Season{Episodes=[firstEp,secondEp]};
            var mini=new LibraryState{Seasons=[sampleSeason]};
            Require(QueueCut(firstEp)==resumeFile && Best(firstEp)==firstEp.Files[1],
                "automatic continuation uses the unfinished cut without changing explicit episode preference");
            Require(StartupTarget(mini)?.File==resumeFile,"startup uses exact watched cut even after one hour");
            resumeFile.Problem="文件已变化";
            Require(StartupTarget(mini)==null,"no automatic fallback to another cut after loss");
            resumeFile.Problem="";resumeFile.Position=5400;
            Require(StartupTarget(mini)==null && CountLocal(sampleSeason)==1,"ignore pending next file");
            secondEp.Files[0].Pending=false;
            Require(StartupTarget(mini)==null,"seek to end cannot start another episode");
            resumeFile.EndedNaturally=true;
            Require(StartupTarget(mini,false)==null,"startup honors disabled consecutive playback");
            Require(StartupTarget(mini)?.Episode==secondEp,"contiguous confirmed next episode");
            sampleSeason.Manual=true;sampleSeason.Status="看完";
            Require(StartupTarget(mini)==null,"no automatic new episode after manual completion");
            sampleSeason.Status="在看";secondEp.Watched=true;
            Require(StartupTarget(mini)==null,"do not wrap to episode one");
            secondEp.Watched=false;secondEp.Number=3;
            Require(StartupTarget(mini)==null,"no startup jumps over missing episodes");
            firstEp.Files.ForEach(f=>f.Pending=true);secondEp.Files[0].Pending=true;
            Require(Next(sampleSeason)==null && !Available(sampleSeason),"pending media can only be opened explicitly");
            await Shot("first");
            pref.Offline=true;pref.WatchFolders=false;
            var root=Environment.GetEnvironmentVariable("ANIME_TEST_MEDIA")!;
            await Import([root]);
            Print(string.Join(";",state.Seasons.Select(s=>s.Name+":"+s.Episodes.Count)));
            var season=state.Seasons.Single(s=>s.Name=="潮声来信");
            Require(season.Episodes.Count>=2,"import and parse");
            await Shot("library");
            var poster=Descendants(pageHost).OfType<Button>().First(b=>AutomationProperties.GetName(b).StartsWith(season.Name+"  ·"));
            if(poster.Focus()){
                await Task.Delay(190);UpdateLayout();
                Require(Descendants((Grid)poster.Parent).OfType<Button>().Any(b=>AutomationProperties.GetName(b)=="播放"&&b.IsHitTestVisible&&((Grid)b.Parent).Opacity>.98),"poster actions visible on keyboard focus");
                await Shot("focused-poster");
            }
            Require(railItems.All(item=>item.Value.button.ToolTip==null &&
                AutomationProperties.GetName(item.Value.button)==item.Key) && collapseButton?.ToolTip==null,
                "rail has accessible names and no hover tips");
            var libraryButton=railItems["番剧库"].button;
            var menu=collapseButton!;
            var icon=Descendants(libraryButton).OfType<TextBlock>().First(t=>t.FontFamily==Design.Icons);
            double iconX=icon.TransformToAncestor(surface).Transform(new Point()).X;
            Press(menu);
            await Task.Delay(300);UpdateLayout();
            Require(RailExtent==ClosedRail && railPanel!.Width==ClosedRail &&
                pageHost.Margin.Left==110 && railItems.Values.All(x=>x.label.Visibility==Visibility.Collapsed) &&
                railItems["番剧库"].button==libraryButton && menu==collapseButton &&
                Math.Abs(icon.TransformToAncestor(surface).Transform(new Point()).X-iconX)<1,
                "rail folds in place with stationary icons");
            Press(menu);
            await Task.Delay(65);
            var beforeReverse=RailExtent;
            Press(menu);
            Require(!SystemParameters.ClientAreaAnimation || Math.Abs(beforeReverse-RailExtent)<1,
                "rail reversal continues from the current position");
            await Task.Delay(290);
            Require(pref.Collapsed && RailExtent==ClosedRail && pageHost.Margin.Left==110,"reversal ends folded");
            Press(menu);
            await Task.Delay(300);UpdateLayout();
            Require(!pref.Collapsed && RailExtent==OpenRail && railItems.Values.All(x=>x.label.Opacity==1 &&
                x.label.Visibility==Visibility.Visible) && pageHost.Margin.Left==214 &&
                AutomationProperties.GetName(menu)=="收起导航","rail expansion completes");
            railItems["收藏"].button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            Require(selectedRail=="收藏" && railItems["番剧库"].button==libraryButton,"navigation retains live button and changes selection");
            settingsTab="常规";Navigate("设置");UpdateLayout();
            var toggle=Descendants(pageHost).OfType<CheckBox>().First(c=>c.IsChecked==true);
            var knob=(FrameworkElement)toggle.Template.FindName("Thumb",toggle);
            Require(knob.HorizontalAlignment==HorizontalAlignment.Right,"enabled switch starts in final position");
            Width=800;await Task.Delay(340);UpdateLayout();
            Require(toggle.IsLoaded&&railItems["设置"].label.Visibility==Visibility.Collapsed&&pageHost.Margin.Left==110,"settings compact navigation keeps current form");
            Navigate("发现");UpdateLayout();
            var search=Descendants(pageHost).OfType<TextBox>().First();
            search.Text="保留搜索词";Width=1230;await Task.Delay(340);UpdateLayout();
            Require(search.IsLoaded&&search.Text=="保留搜索词"&&railItems["发现"].label.Visibility==Visibility.Visible&&pageHost.Margin.Left==214,"discovery expands with search intact");
            Press(collapseButton!);
            await Task.Delay(270);UpdateLayout();
            Require(search.IsLoaded && search.Text=="保留搜索词" && captionTools?.Margin.Left==106,
                "folding keeps search input and moves caption");
            Press(collapseButton!);
            await Task.Delay(270);UpdateLayout();
            ChangeZoom(150);UpdateLayout();
            Require(search.IsLoaded && search.Text=="保留搜索词","zoom retains discovery input");
            ChangeZoom(100);UpdateLayout();
            Button PageButton(string name)=>Descendants(pageHost).OfType<Button>().Single(b=>AutomationProperties.GetName(b)==name);
            Require(pref.Offline&&!PageButton("联网搜索").IsEnabled&&!PageButton("联网刷新").IsEnabled,
                "offline discovery disables search and refresh");
            Press(PageButton("分类"));UpdateLayout();
            var filters=Descendants(pageHost).OfType<TextBox>().Where(t=>t!=search).ToArray();
            filters[0].Text="2020";filters[1].Text="科幻";
            Press(PageButton("春"));UpdateLayout();
            Press(PageButton("放送日历"));UpdateLayout();
            Press(PageButton("周一"));UpdateLayout();
            Press(PageButton("全部放送"));UpdateLayout();
            Require(PageButton("仅看在看").IsVisible,"calendar filter toggles offline");
            Press(PageButton("分类"));UpdateLayout();
            Require(Descendants(pageHost).OfType<TextBox>().Select(t=>t.Text).SequenceEqual(["保留搜索词","2020","科幻"]),
                "category and search fields survive tab switches");
            Press(PageButton("网络设置"));UpdateLayout();
            Require(page=="设置"&&settingsTab=="网络与资料"&&!PageButton("测试 Bangumi 连接").IsEnabled&&
                !PageButton("补全缺失资料").IsEnabled,"discovery opens offline network settings");
            Navigate("发现");await Task.Delay(240);
            libraryButton=railItems["番剧库"].button;
            libraryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            await Task.Delay(210);
            Require(railItems["番剧库"].selection.Opacity>.99&&railItems["发现"].selection.Opacity<.01,"selected background remains on current page");
            Require(page==Library&&selectedRail==Library,"navigation returns to library");
            await CheckPageMotion(season,Print);
            int count=state.Seasons.Sum(s=>Files(s).Count());
            Navigate(Library);
            ApplyFilters(new(){["收藏"]="已收藏"});
            query="unmatched";shelfLimit=999;
            Save();
            await Import([root],auto:true);
            Require(query=="unmatched"&&pref.Filters.Count==1&&shelfLimit==999,"background scan preserves view");
            await Import([root]);
            Require(count==state.Seasons.Sum(s=>Files(s).Count()),"duplicate scan");
            using(var read=new Store(profile.Root))
                Require(page==Library&&query==""&&shelfLimit<999&&pref.Filters.Count==0&&read.Load().Prefs.Filters.Count==0,
                    "manual import commits filters before navigation");
            var stable=await LibraryScanner.ScanAsync(state,state.Roots.ToArray());
            Require(stable.Count>0&&LibraryScanner.Unchanged(state,stable),"unchanged automatic scan skips reconciliation");
            var item=Files(season).First(f=>stable.Entries.ContainsKey(f.Path));
            var savedProblem=item.Problem;
            item.Problem="暂时不可用";
            Require(!LibraryScanner.Unchanged(state,stable),"reconnected file cannot be skipped");
            item.Problem=savedProblem;
            season.Manual=true;season.Status="看完";
            OpenDetail(season);UpdateLayout();
            var heart=Descendants(pageHost).OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="收藏" && b.Content is StackPanel);
            heart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(season.Favorite,"favorite via detail button");
            CheckShelfRecovery(season,Require);
            pref.Filters["收藏"]="未收藏";
            Navigate("收藏");UpdateLayout();
            Require(Pass(season)&&Descendants(pageHost).OfType<TextBlock>().Any(t=>t.Text==season.Name),"favorite visible despite library filter");
            Navigate("番剧库");Require(!Pass(season),"library filter preserved");
            pref.Filters.Clear();OpenDetail(season);
            await Shot("detail");
            Play(season,season.Episodes.First(x=>x.Number==1),null,5.25,true);
            await Task.Delay(3700);
            player!.TogglePause();await Task.Delay(250);
            var captureOverlay=Application.Current.Windows.OfType<PlaybackOverlay>().Single();
            Require(captureOverlay.CaptureButton.IsVisible&&captureOverlay.CaptureButton.IsEnabled,"capture available after pausing");
            Press(captureOverlay.CaptureButton);
            for(int i=0;i<40&&!captureOverlay.CaptureThumb.IsVisible;i++)await Task.Delay(50);
            Require(captureOverlay.CaptureThumb.IsVisible && state.Captures.Count==1&&!state.Captures[0].Subtitles,"clean shot with thumbnail");
            Press(captureOverlay.CaptureThumb);
            Require(captureOverlay.ShotViewer.IsVisible && captureOverlay.ShotImage.Source is BitmapSource,"full picture preview");
            Press(captureOverlay.ShotFavorite);
            Require(state.Captures[0].Favorite,"favorite from preview");
            Press(captureOverlay.ShotClose);
            Require(!captureOverlay.ShotViewer.IsVisible,"return to same player");
            player.Close();await Task.Delay(250);
            Require(state.History.Count==1&&state.History[0].Seconds>0,"actual watching "+state.History.FirstOrDefault()?.Seconds);
            Require(season.Status=="看完"&&Best(Next(season))?.Position>5,"manually watched, progress "+Best(Next(season))?.Position);
            var watched=Next(season)!;
            var cut=Best(watched)!;
            var alternative=new MediaFile{Path="alternate.mkv"};
            watched.Files.Add(alternative);watched.PreferredFileId=alternative.Id;
            Require(ResumeCut(Next(season))==cut&&Best(watched)==alternative,"resume exact cut and retain preferred version");
            watched.PreferredFileId="";watched.Files.Remove(alternative);
            Require(await LibraryScanner.CanResumeAsync(cut),"verify resume target");
            await CheckHistoryReplay(watched,cut,Require);
            var changed=new MediaFile{Path=cut.Path,Size=cut.Size,Fingerprint="different"};
            Require(!await LibraryScanner.CanResumeAsync(changed),"replaced video blocked from automatic resume");
            Navigate("首页");await Shot("home");
            foreach(var k in new[]{"收藏","历史","统计","发现"}){Navigate(k);await Shot(k);}
            foreach(var k in new[]{"外观与首页","媒体库","网络与资料","播放与字幕","常规","数据与备份","关于"}){settingsTab=k;Navigate("设置");await Shot(k);}
            foreach(var k in new[]{"资料","我的评价"}){OpenDetail(season);tab=k;Render();await Shot(k);}
            var editor=currentReview!.Value.Editor;
            editor.Focus();
            editor.Text="待保存的评价";
            editor.Select(1,3);
            Render(true);
            await Task.Delay(120);UpdateLayout();
            Require(currentReview!.Value.Editor.SelectedText=="保存的","review selection survives page reflow");
            await Task.Delay(710);UpdateLayout();
            Require(currentReview.Value.Status.Text.Contains("已保存"),"draft success follows database commit");
            await Shot("draft-saved");
            var review=(StackPanel)((Border)Review(season)).Child;
            ((TextBox)review.Children[1]).Text="先存一段中文长评。\n重开后继续写。";
            var score=(ComboBox)((StackPanel)review.Children[0]).Children[1];
            score.SelectedItem="9";season.Collections.AddRange(["假期补番","喜欢的作品"]);
            OpenDetail(season);tab="我的截图";Render();await Shot("gallery");
            await CheckGallery(season,Require);
            await CheckGalleryEntry(Print);
            Print(await GalleryVisualChecks.RunAsync(Local("gallery-checks")));
            OpenDetail(season,"我的截图");
            Width=798;Height=562;Navigate("番剧库");await Shot("narrow");
            Width=1230;Height=760;
            pref.Theme="深灰";Palette(pref.Theme);Navigate("首页");await Shot("dark");
            await CheckPages(season,Print);
            settingsTab="外观与首页";Navigate("设置");await Shot("zoom-100");
            var controls=zoomControls!.Value;
            var option=collapseOption!;
            Press(collapseButton!);
            await Task.Delay(300);UpdateLayout();
            Require(option.IsChecked==true && option.IsLoaded && controls.value.IsLoaded,
                "settings switch tracks rail and retains the form");
            option.IsChecked=false;
            option.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(300);UpdateLayout();
            Require(!pref.Collapsed && option.IsLoaded && RailExtent==OpenRail,"settings switch expands rail");
            void Press(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<5;i++)Press(controls.larger);
            await Shot("zoom-125");
            Require(controls.value.Text=="125%"&&controls.value.RenderedScale==VisualTreeHelper.GetDpi(this).DpiScaleX*1.25 &&
                controls.value.IsLoaded,"zoom + repaints live labels");
            static double ScreenWidth(FrameworkElement element)=>
                (element.PointToScreen(new Point(element.ActualWidth,0))-element.PointToScreen(new Point())).Length;
            void CheckScale(FrameworkElement option,int percent,string tag){
                var label=Descendants(option).OfType<SharpText>().First(t=>t.RenderedSamples>0);
                var density=ScreenWidth(option)/option.ActualWidth;
                Print($"{tag} zoom={percent} scale={density:0.###} text={label.RenderedScale:0.###}");
                Require(Math.Abs(density-VisualTreeHelper.GetDpi(option).DpiScaleX*percent/100d)<.04,tag+" follows UI zoom");
                Require(Math.Abs(density-label.RenderedScale)<.04,tag+" ink matches popup scale");
            }
            async Task CheckPicker(int percent){
                var picker=Descendants(pageHost).OfType<ComboBox>().First();
                picker.IsDropDownOpen=true;
                try{
                    await Task.Delay(260);
                    var popup=(Popup)picker.Template.FindName("PART_Popup",picker);
                    var opt=(ComboBoxItem)picker.ItemContainerGenerator.ContainerFromIndex(0);
                    CheckScale(opt,percent,"drop-down");
                    Require(Math.Abs(ScreenWidth((FrameworkElement)popup.Child)-ScreenWidth(picker))<=2,
                        "settings drop-down matches the anchor width at "+percent);
                }finally{picker.IsDropDownOpen=false;}
            }
            await CheckPicker(125);
            var standalone=new ContextMenu{Placement=PlacementMode.MousePoint};
            var parent=new MenuItem{Header=new SharpText{Text="菜单"}};
            var child=new MenuItem{Header=new SharpText{Text="子菜单"}};
            parent.Items.Add(child);standalone.Items.Add(parent);
            standalone.IsOpen=true;
            try{
                await Task.Delay(200);
                parent.IsSubmenuOpen=true;
                await Task.Delay(260);
                CheckScale(parent,125,"standalone menu");
                CheckScale(child,125,"nested menu");
            }finally{standalone.IsOpen=false;}
            Press(controls.smaller);UpdateLayout();
            Require(pref.UiZoomPercent==120,"zoom - decreases by five");
            Press(controls.reset);UpdateLayout();
            Require(pref.UiZoomPercent==100&&!controls.reset.IsEnabled,"reset to 100%");
            await CheckPicker(100);
            ChangeZoom(160);await Shot("zoom-150");
            Require(pref.UiZoomPercent==150&&!controls.larger.IsEnabled,"upper zoom limit");
            await CheckPicker(150);
            ChangeZoom(60);await Shot("zoom-80");
            Require(pref.UiZoomPercent==80&&!controls.smaller.IsEnabled,"lower zoom limit");
            await CheckPicker(80);
            ChangeZoom(125);
            FlushEdits();
            Print("PASS FIRST");Close();
        } catch(Exception ex){Print("FAILED "+ex);Application.Current.Shutdown(4);}
    }
}
