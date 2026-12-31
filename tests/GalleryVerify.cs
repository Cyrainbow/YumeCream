using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static AnimeDesk.Ui;

namespace AnimeDesk;

// Real application on a disposable desktop profile. The drawings below are test
// fixtures, intentionally varied in aspect ratio. No media or network required.
internal sealed partial class Shell
{
    static IEnumerable<T> Visuals<T>(DependencyObject node) where T:DependencyObject
    {
        if(node is T value)yield return value;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
            foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(node,i)))yield return child;
    }
    static void Snapshot(Visual view,string path,int width,int height,double dpi=96)
    {
        var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*dpi/96),(int)Math.Ceiling(height*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream=File.Create(path);
        png.Save(stream);
    }
    static void Fixture(string path,int i)
    {
        var drawing=new DrawingVisual();
        int w=i%6==1?440:840,h=i%7==2?360:488;
        string[] sky=["#5D8BA5","#D1897F","#9C94B3","#347272","#54567C","#8DA8A2"];
        string[] land=["#18384D","#572F50","#373653","#194144","#17213B","#214444"];
        using(var pen=drawing.RenderOpen()){
            var fill=new LinearGradientBrush(Ink(sky[i%6]).Color,Ink("#FFE1B3").Color,90);
            pen.DrawRectangle(fill,null,new(0,0,w,h));
            var random=new Random(42+i);
            int r=random.Next(24,57);
            pen.DrawEllipse(Ink("#FFFFE8"),null,new(w*random.Next(2,9)/10.0,h*.32),r,r);
            for(int layer=0;layer<4;layer++){
                var shape=new StreamGeometry();
                using(var g=shape.Open()){
                    g.BeginFigure(new(0,h),true,true);
                    int phase=random.Next(100);
                    for(int x=0;x<=w;x+=5){
                        var y=h*(.42+.14*layer+.10*Math.Sin((x+phase*31)*.011)+.018*Math.Sin(x*.041))+random.Next(6);
                        g.LineTo(new(x,y),true,true);
                    }
                    g.LineTo(new(w,h),true,true);
                }
                pen.PushOpacity(.32+.21*layer);
                pen.DrawGeometry(Ink(land[i%6]),null,shape);
                pen.Pop();
            }
        }
        Snapshot(drawing,path,w,h);
    }

    static async Task ClosePreview(GalleryPreview preview,Action<UIElement,Key> press,bool info=false)
    {
        var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Done()=>closed.TrySetResult();
        preview.Closed+=Done;
        try{
            if(info)press(preview,Key.Escape);
            press(preview,Key.Escape);
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }finally{preview.Closed-=Done;}
    }

    static async Task EqualLengthDamage(string folder,Action<bool,string> check)
    {
        string input=Path.Combine(folder,"pixel.png");
        byte[] png=Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        File.WriteAllBytes(input,png);
        static void Decode(string file){
            using var stream=File.OpenRead(file);
            GalleryBitmap.Read(stream,256);
        }
        foreach(string location in new[]{"default","custom"}){
            string root=Path.Combine(folder,location);
            using var db=new Store(root);
            var data=new LibraryState();
            var archive=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
            var files=new GalleryFiles(root,archive,Decode);
            await files.ImportAsync([input]);
            if(location=="custom")await files.MoveAsync(Directory.CreateDirectory(Path.Combine(folder,"disk")).FullName,true);
            var item=archive.All().Single();
            string zip=root+".zip";
            check(files.Inspect(item)==GalleryPicture.Available&&db.Backup(zip,false),location+" decodable pixel backed up");
            var bad=png.ToArray();
            bad[19]^=1; // Width 1 becomes 0 without changing chunk lengths.
            const string relative="shots/gallery/bad-width.png";
            string path=GalleryPaths.Resolve(root,item.StorageRoot,relative);
            using(var output=File.Open(path,FileMode.CreateNew,FileAccess.Write))output.Write(bad);
            archive.Relocate([(item,item.StorageRoot,relative)]);
            bool rejected=false;
            try{Decode(path);}catch(Exception e)when(e is FormatException or InvalidDataException or NotSupportedException){rejected=true;}
            check(rejected&&files.Inspect(archive.All().Single())==GalleryPicture.Damaged,location+" gallery and WPF reject invalid PNG width");
            bool refused=false;
            try{db.Backup(zip);}catch(IOException){refused=true;}
            string destination=root+"-restored";
            using var copy=new Store(destination);
            var restored=copy.Restore(zip).Captures.Single();
            string file=GalleryPaths.Resolve(destination,restored.StorageRoot,restored.Path);
            check(refused&&restored.Id==item.Id&&File.ReadAllBytes(file).SequenceEqual(png)&&
                new ProfileImages(destination).Picture(restored.Path,1) is {PixelWidth:1,PixelHeight:1},
                location+" protected backup restores the original WPF pixel");
        }
    }

    async Task GallerySafety(Action<string> log,Func<string,Task> snapshot,Action<UIElement,Key> press)
    {
        var failures=new List<string>();
        void Check(bool ok,string message){
            log((ok?"OK ":"FAIL ")+message);
            if(!ok)failures.Add(message);
        }
        var dir=Directory.CreateDirectory(Local("safety")).FullName;
        await EqualLengthDamage(dir,Check);
        await GalleryCodecChecks.RunAsync(dir,Check);
        ArtworkMask(Check);
        var input=Path.Combine(dir,"fresh.png");Fixture(input,3);
        var data=new LibraryState();
        var fixture=new GalleryArchive(data.Captures,()=>{},data.Gallery);
        var adapter=new GalleryFiles(dir,fixture,path=>{
            using var stream=File.OpenRead(path);
            GalleryBitmap.Read(stream,256);
        });
        string Resolve(GalleryItem item)=>GalleryPaths.Resolve(dir,item.StorageRoot,item.Path);
        var path=Path.Combine(dir,"source.mkv");
        File.WriteAllBytes(path,[1,2,3]); // Presence stub, never opened by the decoder.
        var video=new MediaFile{Path=path};
        var ep=new Episode{Number=1,Files=[video]};
        var one=new Season{Name="同名",Number=1,Episodes=[ep]};
        var two=new Season{Name=one.Name,Number=1};
        data.Seasons.AddRange([one,two]);
        await adapter.ImportAsync([input]);
        GalleryItem Shot()=>fixture.All()[0];
        fixture.Link(Shot(),one.Id,ep.Id,video.Id);
        string[]? menu=null;
        bool show=false;
        var dialogs=new GalleryDialogs(Dialog,(title,items)=>{
            menu=items.Select(i=>i.Item1).ToArray();
            if(show)Choose(title,items);
        },_=>{});
        async Task MenuImage(string name){
            await Task.Delay(300);
            var popup=DialogFrame.GetFlyout(this)??throw new InvalidOperationException("Expected image menu");
            var content=(FrameworkElement)popup.Content;
            Snapshot(content,Local(name+".png"),(int)content.ActualWidth,(int)content.ActualHeight,
                VisualTreeHelper.GetDpi(content).PixelsPerInchX);
            popup.Close();await Task.Delay(250);
        }
        var actions=new GalleryCommands(fixture,adapter,dialogs,Resolve,()=>true,()=>true,()=>[],_=>{},(_,_)=>{});
        async Task<string[]> Options(){
            menu=null;
            actions.More(fixture.Groups(data.Seasons).First(g=>g.Primary.Id==Shot().Id),Shot(),"",CancellationToken.None);
            for(int i=0;i<100&&menu==null;i++)await Task.Delay(15);
            return menu??[];
        }
        var names=await Options();
        Check(names.Contains("从头播放")&&!names.Contains("回到这一刻"),"imported image starts at beginning");
        video.Path=Path.Combine(dir,"absent.mkv");
        names=await Options();
        Check(!names.Contains("从头播放")&&!names.Contains("回到这一刻"),"missing video blocked before rescan");
        video.Path=path;
        Check((await Options()).Contains("从头播放"),"original available again");
        await adapter.ImportAsync([input]);
        fixture.Link(fixture.All()[1],two.Id,"","");
        fixture.SetDisplay(bySeries:true);
        using var view=new GalleryPage(fixture,f=>fixture.Groups(data.Seasons,f),dialogs,actions,Resolve,Path.Combine(dir,"thumb"));
        var prior=pageHost.Content;
        pageHost.Content=view;
        view.Present+=PresentGallery;
        var original=Shot();
        var damaged=Resolve(original);
        try{
            await Task.Delay(250);
            int Headers(){
                UpdateLayout();
                return Visuals<SharpText>(view).Count(t=>t.Text.StartsWith("同名")&&t.Text.Contains("第 1 季"));
            }
            Check(Headers()==2,"same title different season identities have distinct headers");
            await snapshot("same-seasons");
            var wall=Visuals<GalleryWall>(view).Single();
            async Task Preview(bool valid){
                UpdateLayout();
                press(wall,fixture.Groups(data.Seasons)[0].Primary.Id==original.Id?Key.Home:Key.End);
                press(wall,Key.Enter);
                await snapshot(valid?"linked-start":"damage-preview");
                var overlay=galleryOverlay??throw new InvalidOperationException("Expected image preview");
                Check(valid?Visuals<Button>(overlay).Any(b=>AutomationProperties.GetName(b)=="从头播放"):
                    Visuals<SharpText>(overlay).Any(t=>t.Text.Contains("已损坏")),"preview action or recovery hint");
                await ClosePreview(overlay,press);
            }
            await Preview(true);
            show=true;
            await Options();await MenuImage("linked-actions");
            two.Name="同名续集";view.Refresh();
            Check(Headers()==2,"renaming preserves two sections");
            fixture.Link(fixture.All()[1],one.Id,"","");view.Refresh();
            Check(Headers()==1,"same season stays together");
            void SelectBroken(string relative,byte[] bytes){
                damaged=GalleryPaths.Resolve(dir,original.StorageRoot,relative);
                using(var output=File.Open(damaged,FileMode.CreateNew,FileAccess.Write))output.Write(bytes);
                fixture.Relocate([(original,original.StorageRoot,relative)]);
                original=Shot();
            }
            SelectBroken("shots/gallery/truncated.png",File.ReadAllBytes(input)[..64]);
            Check(await Task.Run(()=>adapter.Inspect(original))==GalleryPicture.Damaged,"truncated PNG via WPF decoder");
            SelectBroken("shots/gallery/empty.png",[]);
            view.Refresh();
            await Preview(false);
            names=await Options();
            Check(names.Contains("重新定位原图")&&names.Contains("仅移除记录")&&!names.Contains("删除图片"),"broken image menu offers recovery");
            await MenuImage("damage-menu");
        }finally{pageHost.Content=prior;}
        try{await adapter.RelinkAsync(original,input);}catch(IOException){}
        Check(Shot().Id==original.Id&&Shot().Path!=original.Path&&File.Exists(damaged)&&
            File.ReadAllBytes(Resolve(Shot())).SequenceEqual(File.ReadAllBytes(input)),"broken copy replaced without touching original");
        // Model an old archive deletion on this disposable fixture. Use the
        // same command as the gallery menu, including its asynchronous prompt.
        string id=InterruptedCopy.Stage(dir,fixture,one.Id);
        var detached=fixture.All().Single(i=>i.Id==id);
        fixture.Remove([detached]);
        foreach(bool accept in new[]{false,true}){
            async Task<bool> Respond()
            {
                for(int i=0;i<160;i++){
                    await Task.Delay(30);
                    if(!actions.Busy)break;
                    var prompt=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&
                        w.Title=="核对上次删除"&&Visuals<SharpText>(w).Any(t=>t.Text.Contains("没有档案登记")));
                    if(prompt?.Content is not FrameworkElement panel||panel.ActualHeight==0)continue;
                    if(accept)Snapshot(panel,Local("review.png"),(int)panel.ActualWidth,(int)panel.ActualHeight,
                        VisualTreeHelper.GetDpi(panel).PixelsPerInchX);
                    DialogFrame.Answer(prompt,accept);
                    return true;
                }
                return false;
            }
            var response=Respond();
            actions.Recover(CancellationToken.None);
            bool shown=await response;
            for(int i=0;i<160&&actions.Busy;i++)await Task.Delay(30);
            Check(shown&&!actions.Busy&&actions.RecoveryPending!=accept&&File.Exists(Resolve(detached))&&
                fixture.All().All(i=>i.Id!=id)&&Directory.GetFiles(dir,"*.review").Length==(accept?1:0),
                accept?"confirmed detached review retains the file and journal":"cancelled detached review stays pending");
        }
        Check(data.History.Count==0&&video.Position==0,"browsing never records playback");
        await MigratedArtwork(dir,input,Check);
        if(failures.Count>0)throw new InvalidOperationException(string.Join(", ",failures));
    }

    void ArtworkMask(Action<bool,string> check,bool restart=false)
    {
        const string legacy=@"./SHOTS//old.png",derived=@"IMAGES\.\Gallery-card.png",ordinary="images/ordinary.png";
        void Mark(string path,Brush fill){
            var image=new DrawingVisual();
            using(var dc=image.RenderOpen())dc.DrawRectangle(fill,null,new(0,0,160,90));
            var file=Local(path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            Snapshot(image,file,160,90);
        }
        if(!restart){
            Mark("shots/old.png",Brushes.Magenta);
            Mark("images/gallery-card.png",Brushes.Magenta);
            Mark(ordinary,Brushes.Lime);
        }

        // Render the actual page trees. A hidden source must contribute no
        // magenta pixels, even when the image cache still holds the original.
        const int width=1024,height=680;
        var pixels=new int[width*height];
        void RenderCheck(FrameworkElement view,string label,bool privateArt,bool normalArt=false){
            view.Measure(new(width,height));view.Arrange(new(0,0,width,height));view.UpdateLayout();
            var frame=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            frame.Render(view);frame.CopyPixels(pixels,width*4,0);
            int pink=0,green=0;
            foreach(int pixel in pixels){
                if((pixel&0xffffff)==0xff00ff)pink++;
                if((pixel&0xffffff)==0x00ff00)green++;
            }
            check((privateArt?pink>100:pink==0)&&(normalArt?green>100:green==0),
                $"artwork mask {label} gallery={pink} ordinary={green}");
        }
        Season Sample(string name,int minutes)=>new(){Name=name,Series=name,Favorite=true,
            Episodes=[new(){Number=1,Files=[new(){Position=84,Duration=600,UpdatedUtc=DateTime.UtcNow.AddMinutes(-minutes)}]}]};
        var hero=Sample("主图",1);
        var next=Sample("继续观看",2);
        var old=(state.Seasons,pref.Hero,pref.HeroId,pref.HomeRows,page,pageSearch,tab,kind);
        void PagesFor(string phase,bool masked){
            try{
                state.Seasons=[hero,next];
                pref.Hero="指定作品";pref.HeroId=hero.Id;pref.HomeRows=["继续观看"];
                navigation.Initialize("首页");
                check(HomeQuery.Read(state.Seasons,pref,0,4,2).Rows.Single().Seasons.Single()==next,
                    phase+" second season is in the continue row");
                next.Cover="";
                next.Background=derived;
                RenderCheck(Home(),phase+" derived wide",!masked);
                next.Background=legacy;
                RenderCheck(Home(),phase+" legacy wide",!masked);
                next.Cover=ordinary;
                RenderCheck(Home(),phase+" fallback cover",!masked,masked);
                next.Cover=legacy;next.Background="";
                foreach(string route in new[]{Library,"收藏"}){
                    navigation.Initialize(route);
                    RenderCheck(Shelf(),phase+" "+route,!masked);
                }
                tab="剧集";
                RenderCheck(Detail(next,out _),phase+" detail cover",!masked);
                next.Cover=derived;
                RenderCheck(Feature(next),phase+" hero cover",!masked);
                next.Cover=ordinary;
                RenderCheck(Detail(next,out _),phase+" ordinary cover",false,true);
            }finally{
                (state.Seasons,pref.Hero,pref.HeroId,pref.HomeRows,_,pageSearch,tab,kind)=old;
                navigation.Initialize(old.page);
            }
        }
        if(restart){PagesFor("restart",true);return;}
        PagesFor("visible",false);
        var warm=new[]{Picture(derived,640),Picture(legacy,640),Picture(legacy,420),Picture(legacy,480)};
        check(warm.All(image=>image!=null),"protected pictures can be decoded");
        gallery.SetDisplay(blur:true);
        PagesFor("cached",true);
        gallery.SetDisplay(blur:false);
        PagesFor("revealed",false);
        GC.KeepAlive(warm);
    }

    static async Task MigratedArtwork(string folder,string input,Action<bool,string> check)
    {
        foreach(bool dot in new[]{true,false}){
            string label=dot?"dot-prefix":"double-separator";
            string root=Path.Combine(folder,label);
            string zip=root+".zip";
            using(var db=new Store(root)){
                var season=new Season{Name="星海"};
                var data=new LibraryState{Seasons=[season]};
                var archive=new GalleryArchive(data.Captures,()=>db.Save(data),data.Gallery);
                var files=new GalleryFiles(root,archive);
                await files.ImportAsync([input]);
                string path=archive.All().Single().Path.Replace('\\','/');
                string relative=dot?"./"+path:path.Replace("shots/","shots//");
                new ArchiveEdits(data,()=>db.Save(data)).SetArtwork(season,relative,true,true);
                await files.MoveAsync(Directory.CreateDirectory(root+"-disk").FullName,true);
            }
            bool Visible(Store db,string profile){
                var data=db.Load();
                var season=data.Seasons.Single();
                var images=new ProfileImages(profile);
                return data.Prefs.HeroId==season.Id&&images.Picture(season.Background,840) is {PixelWidth:840,PixelHeight:488}
                    &&File.ReadAllBytes(images.Local(season.Background)).SequenceEqual(File.ReadAllBytes(input));
            }
            using(var db=new Store(root)){
                check(Visible(db,root),label+" WPF artwork after moving the gallery");
                db.Backup(zip);
            }
            string destination=root+"-restored";
            using(var db=new Store(destination))db.Restore(zip);
            using(var db=new Store(destination)){
                var shot=db.Load().Captures.Single();
                using var stream=File.OpenRead(GalleryPaths.Resolve(destination,shot.StorageRoot,shot.Path));
                check(GalleryBitmap.Read(stream,256) is {Width:840,Height:488}&&Visible(db,destination),
                    label+" both WPF artwork and gallery picture survive restore and reopen");
            }
        }
    }

    static async Task FilteredExports(string root,Action<bool,string> require)
    {
        string group=Guid.NewGuid().ToString("N");
        var day=new DateTime(2025,5,5,12,0,0,DateTimeKind.Local);
        Capture Version(string name,bool sub)=>new(){Path="shots/"+name,GroupId=group,Subtitles=sub,
            SeasonId="s",EpisodeId="e",FileId="f",CreatedUtc=day.AddDays(sub?1:0).ToUniversalTime()};
        var clean=Version("clean.png",false);
        var sub=Version("sub.png",true);
        Directory.CreateDirectory(Path.Combine(root,"shots"));
        Fixture(Path.Combine(root,clean.Path),0);
        Fixture(Path.Combine(root,sub.Path),1);
        var source=new GalleryArchive([sub,clean],()=>throw new InvalidOperationException("Export changed records"));
        var sharing=new GallerySharing(source,i=>GalleryPaths.Resolve(root,i.StorageRoot,i.Path),()=>true,_=>{});
        async Task Export(string name,GalleryFilter filter,params Capture[] expected)
        {
            string folder=Directory.CreateDirectory(Path.Combine(root,name)).FullName;
            var items=source.Groups([],filter).SelectMany(g=>g.MatchingItems).ToArray();
            string occupied=Path.Combine(folder,Path.GetFileName(expected[0].Path));
            File.WriteAllBytes(occupied,[99]);
            try{
                await sharing.Export(items,folder,new CancellationToken(true));
                throw new InvalidOperationException("Expected cancelled export");
            }catch(OperationCanceledException){}
            require(Directory.GetFiles(folder).Length==1,name+" cancellation writes nothing");
            await sharing.Export(items,folder,CancellationToken.None);
            require(Directory.GetFiles(folder).Length==expected.Length+1&&File.ReadAllBytes(occupied).Single()==99&&
                expected.All(row=>{
                    var path=Path.Combine(folder,Path.GetFileName(row.Path));
                    if(path==occupied)path=Path.Combine(folder,Path.GetFileNameWithoutExtension(row.Path)+" (2).png");
                    return File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.Combine(root,row.Path)));
                }),name+" exports only matching original bytes without overwriting");
        }
        await Export("clean",new(Subtitles:false),clean);
        await Export("captioned",new(Subtitles:true),sub);
        await Export("date-format",new(Date:day.AddDays(1),Format:"PNG"),sub);
        await Export("both",new(),clean,sub);
    }

    async Task<bool> DeleteWithPlan(Season target,bool allow)
    {
        // Observe only the new, in-process confirmation during ShowDialog's
        // nested dispatcher loop. Never send input to the active desktop.
        var existing=Application.Current.Windows.OfType<Window>().ToHashSet();
        var visit=Dispatcher.InvokeAsync(()=>{
            var dialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>
                w.IsVisible&&!existing.Contains(w)&&w.Title=="请确认"&&
                Visuals<SharpText>(w).Any(t=>t.Text.Contains($"删除「{target.Name}」")&&t.Text.Contains("截图登记")));
            if(dialog==null)return false;
            DialogFrame.Answer(dialog,allow);
            return true;
        },System.Windows.Threading.DispatcherPriority.Background);
        Delete(target);
        return await visit;
    }

    async Task Verify()
    {
        void Log(string line)=>File.AppendAllText(Local("verify.log"),line+"\n");
        void Require(bool yes,string label){if(!yes)throw new InvalidOperationException(label);Log("OK "+label);}
        void Click(DependencyObject view,string name){
            UpdateLayout();
            var button=Visuals<Button>(view).FirstOrDefault(b=>AutomationProperties.GetName(b)==name);
            if(button==null||!button.IsEnabled)throw new InvalidOperationException("Unavailable control "+name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Press(UIElement view,Key key)=>view.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(view),Environment.TickCount,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
        async Task Shot(string name){
            await Task.Delay(380);
            UpdateLayout();
            var dpi=VisualTreeHelper.GetDpi(this).PixelsPerInchX;
            Snapshot(stage,Local(name+".png"),(int)stage.ActualWidth,(int)stage.ActualHeight,dpi);
            Log($"VIEW {name} dpi={dpi} {stage.ActualWidth:F0}x{stage.ActualHeight:F0}");
        }
        try{
            if(Environment.GetCommandLineArgs().Contains("--gallery-hd")){
                Hide();
                await GalleryHdChecks.RunAsync(Local("gallery-hd"),Log);
                Log("PASS GALLERY HD");Close();return;
            }
            Width=1170;Height=764;
            if(File.Exists(Local("done"))){
                Require(InterruptedCopy.Reviewed(profile.Root,gallery,File.ReadAllText(Local("done"))),
                    "startup retired the interrupted copy plan without discarding bytes");
                Require(message.Visibility==Visibility.Visible&&message.Child is SharpText notice&&
                    notice.Text==GalleryCommands.RetainedCopyNotice,"startup displayed partial copy notice");
                Navigate(GalleryRoute);
                await Shot("reopened");
                Require(gallery.BySeries&&gallery.Blur&&gallery.Albums.Count==1&&gallery.All().Count==100,
                    "mode, mask, album and 100 files survived close and reopen");
                ArtworkMask(Require,restart:true);
                Require(gallery.Groups(state.Seasons,new(AlbumId:gallery.Albums[0].Id)).Count==8,"album membership");
                Require(state.History.Count==0,"no preview sessions after restart");
                Log("PASS GALLERY RESTART");Close();return;
            }
            if(Environment.GetCommandLineArgs().Contains("--gallery-stress"))
                Log(await GalleryVisualChecks.RunAsync(Local("gallery-stress"),true));
            await GallerySafety(Log,Shot,Press);
            await CheckGalleryEntry(Log);
            await FilteredExports(Local("filtered-exports"),Require);
            Click(railLayer,"首页");Click(railLayer,GalleryRoute);
            await Shot("empty");
            var folder=Directory.CreateDirectory(Local("fixture")).FullName;
            var inputs=Enumerable.Range(0,100).Select(i=>Path.Combine(folder,$"{i:D3}.png")).ToArray();
            for(int i=0;i<100;i++)Fixture(inputs[i],i);
            var data=new DataObject();data.SetData(DataFormats.FileDrop,inputs);
            galleryPage!.Import((string[])data.GetData(DataFormats.FileDrop)!);
            for(int i=0;i<800&&GalleryBusy;i++)await Task.Delay(40);
            Require(!GalleryBusy&&gallery.All().Count==100&&inputs.All(File.Exists),"imported 100 managed copies");
            var season=new Season{Name="海湾来信",Series="海湾来信",Number=1};
            var other=new Season{Name="山间邮局",Series="山间邮局",Number=2};
            state.Seasons.AddRange([season,other]);
            var first=gallery.All().Take(8).ToArray();
            var export=Directory.CreateDirectory(Local("exports")).FullName;
            var sharing=new GallerySharing(gallery,GalleryPath,()=>true,Log);
            await sharing.Export(first,export,CancellationToken.None);
            await sharing.Export(first,export,CancellationToken.None);
            try{
                await sharing.Export(first,export,new CancellationToken(true));
                throw new InvalidOperationException("Cancelled export");
            }catch(OperationCanceledException){}
            Require(Directory.GetFiles(export).Length==16&&first.All(i=>
                File.ReadAllBytes(GalleryPath(i)).SequenceEqual(File.ReadAllBytes(Path.Combine(export,Path.GetFileName(i.Path))))),
                "batch export originals, collision and cancellation");
            gallery.CreateAlbum("远山",first);
            for(int i=0;i<8;i++)gallery.Link(first[i],i<4?season.Id:other.Id,"","");
            message.Visibility=Visibility.Collapsed;
            var rows=gallery.Groups(state.Seasons);
            gallery.SetFavorite([rows[2].Primary,rows[4].Primary],true);
            foreach(var skin in new[]{"浅灰","深灰"}){
                Navigate("首页");pref.Theme=skin;Palette(skin);Navigate(GalleryRoute);
                string mode=Dark?"dark":"light";
                await Shot(mode);
                var wall=Visuals<GalleryWall>(pageHost).Single();
                Press(wall,Key.Home);Press(wall,Key.Space);
                Require(wall.Selected.Count==1,"keyboard selection");
                await Shot(mode+"-selected");
                Require(Visuals<Button>(pageHost).Any(b=>AutomationProperties.GetName(b)=="导出 1 张"),
                    "batch export button displays file count");
                Press(wall,Key.Escape);
                Press(wall,Key.Enter);
                await Shot(mode+"-preview");
                var preview=galleryOverlay??throw new Exception("missing preview");
                Require(preview.CurrentImage!=null&&!foreground.IsVisible,"immersive display");
                Click(preview,"图片信息");await Shot(mode+"-info");
                Click(preview,"全屏");await Task.Delay(200);
                Require(galleryFullScreen&&WindowState==WindowState.Maximized,"enter fullscreen");
                Press(preview,Key.Escape);
                Require(!galleryFullScreen&&galleryOverlay==preview,"leave fullscreen");
                await ClosePreview(preview,Press,info:true);
                Require(galleryOverlay==null&&foreground.IsVisible,"return to wall");
                Click(pageHost,"收藏");await Shot(mode+"-favorites");
                Click(pageHost,"全部");Click(pageHost,"搜索番剧");
                Visuals<TextBox>(pageHost).First().Text="海湾";
                await Shot(mode+"-search");
                Require(gallery.Groups(state.Seasons,new(Text:"海湾")).Count==4,"title search");
                Click(pageHost,"全部");
            }
            var checks=gallery.All().Take(32).ToArray();
            foreach(var picture in checks.Skip(8))gallery.Link(picture,season.Id,"","");
            OpenDetail(season);tab="我的截图";Render();await Shot("detail");
            Require(Visuals<Button>(pageHost).Count(b=>AutomationProperties.GetName(b)=="截图选项")==24,
                "large season bounds decoded thumbnails");
            Click(pageHost,"下一页");UpdateLayout();
            Require(Visuals<Button>(pageHost).Count(b=>AutomationProperties.GetName(b)=="截图选项")==4,
                "last page contains remaining pictures");
            Navigate(GalleryRoute);
            Width=794;Height=552;ApplyZoom(125);await Shot("compact");
            Click(pageHost,"按番剧");await Shot("series");
            Click(pageHost,"模糊缩略图");await Shot("masked");
            Require(gallery.Blur&&gallery.BySeries&&state.History.Count==0,"masked album and preview isolation");
            var maskedWall=Visuals<GalleryWall>(pageHost).Single();
            Press(maskedWall,Key.Home);Press(maskedWall,Key.Enter);
            await Dispatcher.InvokeAsync(()=>UpdateLayout(),System.Windows.Threading.DispatcherPriority.Background);
            var maskedPreview=galleryOverlay??throw new Exception("missing masked preview");
            Require(maskedPreview.CurrentImage==null,"masked preview starts hidden");
            Click(maskedPreview,"显示这张图片");
            await maskedPreview.CurrentLoad.WaitAsync(TimeSpan.FromSeconds(3));
            Require(maskedPreview.CurrentImage!=null&&gallery.Blur,"explicit reveal is local to the preview");
            Press(maskedPreview,Key.Right);
            Require(maskedPreview.CurrentImage==null,"next image is hidden again");
            await ClosePreview(maskedPreview,Press);
            var legacy="./"+checks[0].Path.Replace('\\','/').Replace("shots/","shots//");
            archive.SetArtwork(season,legacy,true,true);
            Require(Picture(legacy,256)!=null&&FeatureImage(season,true)==null&&FeatureImage(season,false)==null,
                "mask covers legacy gallery paths on home and detail");
            var background=CopyArt(inputs[0],false,fromGallery:true)??throw new Exception("gallery artwork copy");
            archive.SetArtwork(season,background,true,true);
            Require(GalleryView.ManagedArtwork(@"shots\old.png")&&FeatureImage(season,true)==null&&
                FeatureImage(season,false)==null,"mask covers derived gallery art on home and detail");
            gallery.SetDisplay(blur:false);
            Require(FeatureImage(season,true)!=null,"reveal gallery background");
            gallery.SetDisplay(blur:true);
            var unrelated=new Season{Name=season.Name,Series="独立测试档案"};
            state.Seasons.Add(unrelated);
            Save();
            var id=InterruptedCopy.Stage(profile.Root,gallery,season.Id);
            var before=state.Captures.ToArray();
            message.Visibility=Visibility.Collapsed;
            Require(!await DeleteWithPlan(season,false)&&!preparingChange&&message.Visibility==Visibility.Visible&&
                message.Child is SharpText warning&&warning.Text.Contains("截图")&&state.Seasons.Contains(season)&&
                state.Captures.SequenceEqual(before)&&GalleryRecovery.Pending(profile.Root),
                "archive deletion blocked before confirmation and backup while its picture needs recovery");
            Require(await DeleteWithPlan(unrelated,true),"unrelated same-name archive reaches deletion confirmation");
            for(int i=0;i<800&&preparingChange;i++)await Task.Delay(40);
            Require(!preparingChange&&!state.Seasons.Contains(unrelated)&&state.Seasons.Contains(season)&&
                state.Captures.SequenceEqual(before)&&GalleryRecovery.Pending(profile.Root),
                "unrelated archive removed after protective backup without changing the pending pictures");
            File.WriteAllText(Local("done"),id);
            Log("PASS GALLERY");Close();
        }catch(Exception e){Log("FAIL "+e);Application.Current.Shutdown(4);}
    }
}

// Only compiled for the disposable GalleryOnly harness. Leave the plan at a
// deterministic boundary for the next process to discover during real startup.
file static class InterruptedCopy
{
    internal static string Stage(string root,GalleryArchive archive,string seasonId)
    {
        archive.EnsureCaptureIds();
        var item=archive.ForSeason(seasonId).First(i=>i is {Imported:true,StorageRoot:""});
        var operation=GalleryRecovery.Begin(root,archive.DeleteReceipt,[item],default);
        var target=operation.Targets().Single();
        File.WriteAllBytes(target.Safety,File.ReadAllBytes(target.File)[..8]);
        return item.Id;
    }

    internal static bool Reviewed(string root,GalleryArchive archive,string id)
    {
        var item=archive.All().Single(i=>i.Id==id);
        var path=GalleryPaths.Resolve(root,item.StorageRoot,item.Path);
        var safety=Directory.GetFiles(Path.GetDirectoryName(path)!,Path.GetFileName(path)+".*.recover").Single();
        return !GalleryRecovery.Pending(root)&&Directory.GetFiles(root,".gallery-delete-*.review").Length==1&&
            File.ReadAllBytes(safety).SequenceEqual(File.ReadAllBytes(path)[..8]);
    }
}
