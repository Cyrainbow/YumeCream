using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Automation;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using static AnimeDesk.Ui;
namespace AnimeDesk;
internal sealed partial class Shell {
 [DllImport("user32.dll")]static extern bool PostMessageW(nint hwnd,int msg,nint w,nint l);
 [DllImport("user32.dll")]static extern bool IsWindowEnabled(nint hwnd);
 static IEnumerable<T> All<T>(DependencyObject element)where T:DependencyObject {
    if(element is T row)yield return row;
    for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)foreach(var e in All<T>(VisualTreeHelper.GetChild(element,i)))yield return e;
 }
 async Task Verify(){
  void Log(string line)=>File.AppendAllText(Local("verify.log"),line+"\n");
  void Assert(bool ok,string label){if(!ok)throw new InvalidOperationException(label);}
  void Click(DependencyObject node,string name)=>All<Button>(node).First(b=>AutomationProperties.GetName(b)==name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  try {
   Assert(SoftBorder.Outline(new Size(20,20),0).IsFrozen,"unfrozen rectangular outline");
   Width=1060;Height=690;
   if(int.TryParse(Environment.GetEnvironmentVariable("ANIME_TEST_ZOOM"),out var zoom))ApplyZoom(zoom);
   Log("Dialog UI zoom "+pref.UiZoomPercent+"%");
   await Task.Delay(100);
   foreach(var skin in new[]{"浅灰","深灰"}) {
    Ui.Palette(skin);pref.Theme=skin;
    Navigate("番剧库");
    void DisplayAndWait(string name,Action show){
       var before=stage.Children.Count;
       show();
       // Only the test runner blocks for non-modal windows. Production keeps
       // the library enabled so it can intercept the click outside the menu.
       if(ActiveFlyout is {} picker){
         var wait=new DispatcherFrame();
         picker.Closed+=(_,_)=>wait.Continue=false;
         Dispatcher.PushFrame(wait);
       }
       Assert(ActiveFlyout==null && before==stage.Children.Count,"input shield leak "+name);
    }
    void Test(string name,Action show,Key key=Key.Escape,string focus=""){
       var existing=Application.Current.Windows.OfType<Window>().Where(w=>w.IsVisible).ToHashSet();
       Window? target=null;
       bool seen=false;
       Exception? error=null;
       var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(name=="search"?340:190)};
       timer.Tick+=(_,_)=>{
         if(seen){timer.Stop();if(target?.IsVisible==true){target.Close();error=new Exception("keyboard action timed out");}return;}
         seen=true;
         try{
           target=Application.Current.Windows.OfType<Window>().First(w=>!existing.Contains(w)&&w.IsVisible);
           bool outsideDismiss=name is "search" or "searchClose" or "choose" or "filter" or "add" or "files" or "versions" or "subject" or "status";
           Assert(outsideDismiss ? ActiveFlyout==target : ActiveFlyout==null,"wrong dismissal behavior "+name);
           target.UpdateLayout();
           var frame=(Grid)target.Content;
           Assert(frame.Clip!=null&&target.AllowsTransparency&&frame.ActualWidth>250&&frame.ActualHeight>80,"window geometry");
           Assert(!frame.Clip!.FillContains(new Point(0,0))&&frame.Clip.FillContains(new Point(50,50)),"soft corner");
           Assert(target.FontFamily==Design.Font,"UI font");
           Assert(All<SharpText>(frame).Any(t=>t.RenderedSamples>0&&Math.Abs(Design.GetZoom(t)-Design.Zoom)<.001),"dialog zoom");
           if(name=="search"){
             Assert(frame.Opacity>.99,"search frame stayed transparent");
             var search=All<TextBox>(frame).Single();
             Assert(search.IsKeyboardFocusWithin,"search did not accept immediate keyboard input");
           }
           if(name=="filter"){
             var combo=All<ComboBox>(frame).First();
             combo.IsDropDownOpen=true;
             combo.UpdateLayout();
             var item=(ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(0);
             Assert(item.Focus()&&combo.IsDropDownOpen,"dropdown item focus");
             var escape=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(item),0,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};
             target.RaiseEvent(escape);
             Assert(!escape.Handled&&target.IsVisible,"dialog intercepted dropdown Escape");
             escape.RoutedEvent=Keyboard.KeyDownEvent;
             item.RaiseEvent(escape);
             Assert(!combo.IsDropDownOpen&&target.IsVisible,"Escape did not dismiss just the dropdown");
           }
           if(name=="match"){
             var query=All<TextBox>(frame).Single();
             var hint=All<Button>(frame).Single(b=>AutomationProperties.GetName(b).StartsWith("查看前作关联的续集"));
             var initial=query.Text;
             Assert(query.IsKeyboardFocusWithin&&initial.Length>0&&query.SelectedText==initial,"match title should be ready for replacement");
             Assert(hint.IsVisible,"missing sequel shortcut");
             query.Text="其他番剧";target.UpdateLayout();
             Assert(!hint.IsVisible,"old sequel suggested for unrelated manual search");
             query.Text=initial;target.UpdateLayout();
             Assert(hint.IsVisible,"restoring the original title should restore the shortcut");
           }
           if(name=="crop") {
             var slide=All<Slider>(target).Single();
             var knob=All<System.Windows.Controls.Primitives.Thumb>(slide).Single();
             Assert(All<SoftBorder>(knob).Any() && knob.ActualHeight>=15,"slider thumb");
             var image=All<Image>(target).First();
             var initial=image.Source;slide.Value=.7;target.UpdateLayout();
             Assert(!ReferenceEquals(image.Source,initial)&&image.Clip!=null,"slider updates clipped preview");
           }
           Assert(frame.ActualHeight<=SystemParameters.WorkArea.Height && frame.ActualWidth<=SystemParameters.WorkArea.Width,"window bounds");
           Assert(All<Button>(frame).All(b=>b.ActualWidth>0&&b.ActualHeight>0),"button size");
           var selected=All<Button>(target).FirstOrDefault(b=>b.IsKeyboardFocused);
           var focused=selected!=null?AutomationProperties.GetName(selected):"";
           Log($"{skin} {name}: {target.ActualWidth}x{target.ActualHeight} focused={focused}, {GlyphAudit.Check(frame,name)}");
           foreach(var scale in new[]{1d,1.5}){
             var img=new RenderTargetBitmap((int)Math.Ceiling(scale*frame.ActualWidth),(int)Math.Ceiling(scale*frame.ActualHeight),96*scale,96*scale,PixelFormats.Pbgra32);
             img.Render(frame);
             var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(img));
             using var dest=File.Create(Local($"{skin}-{name}-{scale}.png")); enc.Save(dest);
           }
           if(focus!="")Assert(focused==focus&&selected!.IsDefault,"unsafe focus");
           if(name=="restoreFields"){
             Click(target,"选中");target.UpdateLayout();
             Assert(All<Button>(target).Count(b=>AutomationProperties.GetName(b)=="撤回")==1,"one field selected");
             Click(target,"撤回");target.UpdateLayout();
             Assert(!All<Button>(target).Any(b=>AutomationProperties.GetName(b)=="撤回"),"field deselected");
             Click(target,"选中");
           }
           if(name is "correctBatch" or "correctLarge"){
             timer.Stop();
             All<TextBox>(target).Last().Text=name=="correctBatch"?"5":"2";
             All<CheckBox>(target).Last().IsChecked=true;
             Test(name=="correctBatch"?"correctPreview":"fullPreview",()=>Click(target,"预览并确认"),Key.Enter,"取消");
             Assert(target.IsVisible,"cancel closed the editor");
             Click(target,"关闭");
             return;
           }
           if(name=="resolvedReview"){
             timer.Stop();
             Contains("同一集有其他版本");
             Assert(!All<SharpText>(frame).Any(t=>t.Text.Contains("超时")),"stale timeout after successful parse");
             Assert(All<TextBox>(target).Count(t=>t.Text=="")==3,"review must not propose made-up coordinates");
             Click(target,"关闭");
             return;
           }
           if(name=="correctTimeout"){
             timer.Stop();
             var fields=All<TextBox>(target).ToArray();
             Assert(fields.Length==3&&fields.All(t=>t.Text==""),"unparsed coordinates must stay blank");
             Contains("文件名识别超时");
             fields[0].Text="混放样例";fields[1].Text="1";fields[2].Text="73";
             Test("timeoutConfirm",()=>Click(target,"预览并确认"),Key.Enter,"取消");
             Assert(target.IsVisible,"cancel closed the timeout form");
             Click(target,"关闭");
             return;
           }
           if(name=="correctReview"){
             timer.Stop();
             var input=All<TextBox>(target).First();
             Assert(input.Text==""&&All<CheckBox>(target).Count()==1,"placeholder cannot be the initial target");
             All<CheckBox>(target).Single().IsChecked=true;
             Test("blankReview",()=>Click(target,"预览并确认"),Key.Enter,"知道了");
             input.Text="混放样例";
             Test("reviewConfirm",()=>Click(target,"预览并确认"),Key.Enter,"取消");
             Assert(target.IsVisible,"cancel closed the review form");
             Click(target,"关闭");
             return;
           }
           void Contains(string text)=>Assert(All<SharpText>(frame).Any(t=>t.Text.Contains(text)),name+" missing "+text);
           if(name=="linkPreview"){
             Contains("2 个视频关联到 混放样例 · 第 2 季");Contains("不会用于本次编号");
             Contains("S02E01.mkv → 正片 1");Contains("S02E13.mkv → 正片 13 · 合并为 2 个版本 · 已看");
           }
           if(name=="unverifiedLink"){
             Contains("旧档案没有足够的内容记录");Contains("作为新版本添加");Contains("旧版归属");
           }
           if(name=="fullPreview"){
             Contains("把 72 个文件");Contains("混放样例 S01E72.mkv → 正片 73");
             Assert(!All<SharpText>(frame).Any(t=>t.Text.Contains("S02E")||t.Text.Contains("其他作品")),"foreign seasons leaked");
             var view=All<ScrollViewer>(frame).First(v=>v.ScrollableHeight>0);
             view.ScrollToEnd();target.UpdateLayout();
             Assert(view.VerticalOffset>0&&Math.Abs(view.ScrollableHeight-view.VerticalOffset)<1,"end of preview unreachable");
           }
           if(name=="blankReview")Contains("请先填写目标系列名");
           if(name=="reviewConfirm"){Contains("待确认 · 混放样例");Contains("合并版本");Contains("替换此目录");}
           if(name=="ignoredRoot")Contains("解除关联");
           if(name=="correctPreview"){Contains("把 2 个文件");Contains("正片 5");Contains("正片 6");}
           if(name=="rootPreview")Contains("重映射 3 个视频");
           if(name=="rootConflict")Contains("识别规则冲突");
           if(key==Key.None){Click(target,"关闭");timer.Stop();return;}
           var hwnd=new WindowInteropHelper(target).Handle;
           PostMessageW(hwnd,0x100,KeyInterop.VirtualKeyFromKey(key),1);
           PostMessageW(hwnd,0x101,KeyInterop.VirtualKeyFromKey(key),1);
           timer.Interval=TimeSpan.FromMilliseconds(500);
         }catch(Exception ex){error=ex;target?.Close();timer.Stop();}
       };
       timer.Start();DisplayAndWait(name,show);timer.Stop();
       if(error!=null)throw error;
       Assert(seen&&(target==null||!target.IsVisible),"dialog failed "+name);
    }
    bool result=true;
    Test("confirm",()=>result=Confirm("将删除本季的档案、评价和历史，保留硬盘上的视频文件。操作前会自动备份。确定删除？"),Key.Enter,"取消");
    Assert(!result,"enter activated destructive action");
    Test("escape",()=>result=Confirm("确认退出当前播放？"),Key.Escape,"取消");
    Assert(!result,"escape activated destructive action");
    Test("alert",()=>Warn("请检查名称、年份、季度和总集数。"),Key.Enter,"知道了");
    Test("search",QuickFind);
    Test("searchClose",QuickFind,Key.None);
    var beforeHide=stage.Children.Count;
    QuickFind();
    await Task.Delay(240);
    var searchBox=ActiveFlyout??throw new Exception("missing search before boss hide");
    if(skin=="深灰")searchBox.Close(); // Interrupt the fade as well as a fully open search.
    BossHide();
    RestorePrivacy();
    Assert(ActiveFlyout==null&&!searchBox.IsVisible&&stage.Children.Count==beforeHide,"boss hide left a search shield");
    // Clicking in the search body must not dismiss. A later press on the
    // shield must neither activate a page button nor change the selection.
    var originalPage=page;
    var originalDetail=detail;
    QuickFind();
    var active=ActiveFlyout??throw new Exception("missing outside-click fixture");
    QuickFind();
    await Task.Delay(240);
    Assert(active==ActiveFlyout && active.IsVisible,"duplicate quick search");
    MouseButtonEventArgs Press()=>new(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Mouse.MouseDownEvent};
    All<TextBox>(active).Single().RaiseEvent(Press());
    await Task.Delay(140);
    Assert(active.IsVisible,"inside click dismissed search");
    var layer=(Grid)stage.Children[stage.Children.Count-1];
    Assert(layer.IsHitTestVisible && layer.ActualWidth==stage.ActualWidth && layer.ActualHeight==stage.ActualHeight,"shield geometry");
    void PressOutside(Grid shield){
       var press=Press();
       shield.RaiseEvent(press);
       Assert(press.Handled,"outside press not consumed");
       Assert(ActiveFlyout!=null && shield.Parent==stage,"outside press removed the shield before release");
       {
          var release=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=Mouse.MouseUpEvent};
          shield.RaiseEvent(release);
          Assert(release.Handled && !shield.IsMouseCaptured,"outside release leaked to a library tile");
       }
    }
    PressOutside(layer);
    await Task.Delay(310);
    Assert(!active.IsVisible&&ActiveFlyout==null&&originalPage==page&&originalDetail==detail,"click escaped search");
    Log("OK search inside / outside click and cleanup "+skin);
    // Submit the first result in a live window, keeping the keyboard route
    // distinct from the click on the close button and Escape above.
    var match=new Season{Name="海岸测试",Series="海岸测试",Number=1};
    state.Seasons.Add(match);
    var submit=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(90)};
    Exception? failure=null;
    bool submitted=false;
    submit.Tick+=(_,_)=>{
       var dialog=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w!=this&&w.IsVisible);
       if(dialog==null)return;
       try {
         if(submitted)throw new Exception("search did not close after selecting a result");
         var input=All<TextBox>(dialog).Single();
         input.Text="海岸";
         dialog.UpdateLayout();
         submitted=true;
         if(skin=="浅灰"){
            var hwnd=new WindowInteropHelper(dialog).Handle;
            PostMessageW(hwnd,0x100,KeyInterop.VirtualKeyFromKey(Key.Enter),1);
            PostMessageW(hwnd,0x101,KeyInterop.VirtualKeyFromKey(Key.Enter),1);
         }else{
            var hit=All<Button>(dialog).Single(b=>AutomationProperties.GetName(b).Contains(match.Name));
            hit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
         }
         submit.Interval=TimeSpan.FromMilliseconds(700);
       }catch(Exception ex){failure=ex;submit.Stop();dialog.Close();}
    };
    submit.Start();DisplayAndWait("search submit",QuickFind);submit.Stop();
    if(failure!=null)throw failure;
    Assert(submitted&&detail==match,"search selection lost during fade");
    Log("OK search selection after fade "+skin);
    Navigate("番剧库");
    state.Seasons.Remove(match);
    var demo=new Season{Name="片名示例",Series="片名示例",Number=2};
    var f=new MediaFile{Path=@"E:\番剧示例\片名 S02E04.mkv",Pending=true,Reason="归属待确认"};
    var ep=new Episode{Files=[f],Number=4};
    demo.Episodes.Add(ep);
    demo.Locked.Add("Name");demo.Locked.Add("Year");demo.Locked.Add("Summary");
    demo.Metadata.Name="原名示例";demo.Metadata.Summary="来自已保存的资料";
    var layers=stage.Children.Count;
    var initialStatus=demo.Status;
    var initialFilters=pref.Filters.ToArray();
    foreach(var current in new[]{"更多","观看状态","筛选","添加","文件与版本"}){
       switch(current){
          case "筛选":Filter();break;
          case "添加":AddMenu();break;
          case "文件与版本":ManageFiles(demo);break;
          default:Options(demo);break;
       }
       await Task.Delay(70);
       Window picker=ActiveFlyout??throw new Exception("no shield for "+current);
       if(current=="观看状态"){
          Click(picker,"设置观看状态");
          Assert(!picker.IsVisible,"more menu survived status selection");
          await Task.Delay(70);
          picker=ActiveFlyout??throw new Exception("status menu missing");
          Assert(picker.Title=="观看状态","wrong submenu");
       }
       Assert(picker.IsVisible && picker.Owner==this && stage.Children.Count==layers+1,"wrong picker owner or duplicate shield");
       if(current=="筛选")All<ComboBox>(picker).First().SelectedIndex=1;
       var key=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(this),Environment.TickCount,Key.Return){RoutedEvent=Keyboard.PreviewKeyDownEvent};
       RaiseEvent(key);
       Assert(key.Handled && picker.IsVisible,"background shortcut leaked through "+current);
       var mask=(Grid)stage.Children[stage.Children.Count-1];
       var nav=railItems["首页"].button;
       var location=nav.TranslatePoint(new Point(nav.ActualWidth/2,nav.ActualHeight/2),stage);
       Assert(stage.InputHitTest(location)==mask,"shield missed navigation");
       Assert(stage.InputHitTest(new Point(stage.ActualWidth-32,stage.ActualHeight-32))==mask,"shield missed whitespace");
       PressOutside(mask);
       await Task.Delay(45);
       Assert(ActiveFlyout==null&&!picker.IsVisible&&stage.Children.Count==layers,"overlay not cleared for "+current);
       Assert(page=="番剧库"&&detail==null&&demo.Status==initialStatus&&!demo.Manual,"action leaked through "+current);
       Assert(pref.Filters.SequenceEqual(initialFilters),"dismissal applied filter changes");
    }
    Log("OK menu outside click, nested status, filters and shield release "+skin);
    Test("status",()=>Status(demo));
    Test("correct",()=>Correct(demo,ep,f));
    const string sourceRoot=@"E:\番剧示例",targetRoot=@"E:\迁移示例";
    var next=new Episode{Number=5,Watched=true,Files=[new(){Path=sourceRoot+@"\片名 S02E05.mkv"}]};
    var pending=new Episode{Number=6,Files=[new(){Path=sourceRoot+@"\片名 S02E06.mkv",Pending=true}]};
    demo.Episodes.AddRange([next,pending]);
    state.Seasons.Add(demo);
    state.Roots.Add(sourceRoot);
    var first=new FolderBinding(sourceRoot,demo.Id,0);
    var second=new FolderBinding(targetRoot,demo.Id,5);
    state.FolderRules.Add(first);
    Test("correctBatch",()=>Correct(demo,ep,f));
    Test("rootPreview",()=>ConfirmRootMove(sourceRoot,targetRoot),Key.Enter,"取消");
    string reserved=targetRoot+@"\片名 S02E04.mkv";
    state.IgnoredPaths.Add(reserved);
    Test("ignoredRoot",()=>ConfirmRootMove(sourceRoot,targetRoot),Key.Enter,"知道了");
    Assert(state.IgnoredPaths.Remove(reserved),"migration dropped ignored path");
    state.FolderRules.Add(second);
    Test("rootConflict",()=>ConfirmRootMove(sourceRoot,targetRoot),Key.Enter,"知道了");
    Assert(ep.Number==4&&ep.Files.Single()==f&&f.Pending&&next.Watched&&next.Number==5&&pending.Files.Single().Pending&&
        state.Roots.Contains(sourceRoot)&&f.Path.StartsWith(sourceRoot)&&state.FolderRules.Contains(first)&&state.FolderRules.Contains(second),
        "canceled correction or conflicted migration changed library");
    state.FolderRules.Remove(second);state.FolderRules.Remove(first);state.Roots.Remove(sourceRoot);
    state.Seasons.Remove(demo);demo.Episodes.Remove(next);demo.Episodes.Remove(pending);
    var mixed=new Season{Series="混放样例",Name="混放样例"};
    for(int i=1;i<=72;i++)mixed.Episodes.Add(new(){Number=i,Files=[new(){Path=$@"{sourceRoot}\混放样例 S01E{i:00}.mkv"}]});
    var later=new Season{Series=mixed.Series,Name=mixed.Name,Number=2,Episodes=[new(){Number=1,
        Files=[new(){Path=sourceRoot+@"\混放样例 S02E01.mkv"}]}]};
    var other=new Season{Series="其他作品",Name="其他作品",Episodes=[new(){Number=1,Files=[new(){Path=sourceRoot+@"\其他作品 S01E01.mkv"}]}]};
    var unassigned=new MediaFile{Path=sourceRoot+@"\原始片名 S01E01.mkv",Pending=true,Reason=Season.FolderConflict};
    var held=new Episode{Number=1,Files=[unassigned]};
    var review=new Season{Name="待确认 · 混放样例",Series="待确认 · 混放样例",Episodes=[held],FolderReviewSource=new("混放样例",1)};
    state.Seasons.AddRange([mixed,later,other,review]);
    Test("correctLarge",()=>Correct(mixed,mixed.Episodes[0],mixed.Episodes[0].Files.Single()));
    Test("correctReview",()=>Correct(review,held,unassigned));
    Assert(unassigned.Pending&&held.Files.Single()==unassigned&&mixed.Episodes.Count==72&&later.Episodes.Single().Files.Count==1&&
        !state.FolderRules.Any(r=>r.Folder==sourceRoot),"preview or cancellation changed mixed folder");
    foreach(var season in new[]{mixed,later,other,review})state.Seasons.Remove(season);
    var timeoutFile=new MediaFile{Path=sourceRoot+@"\样例 S01E03.mkv",Pending=true,NumberOrigin=NumberSource.Unparsed};
    var placeholder=new Season{FolderReviewSource=DeferredName.Owner,Number=0,Episodes=[new(){Number=0,Files=[timeoutFile]}]};
    state.Seasons.Add(placeholder);
    Test("correctTimeout",()=>Correct(placeholder,placeholder.Episodes.Single(),timeoutFile));
    Assert(timeoutFile.Pending&&placeholder.Episodes.Single().Files.Single()==timeoutFile,"cancel changed a pending timeout");
    timeoutFile.Reason=DeferredName.Versions;
    timeoutFile.NumberOrigin=NumberSource.Review;
    Test("resolvedReview",()=>Correct(placeholder,placeholder.Episodes.Single(),timeoutFile));
    Assert(timeoutFile.Pending&&timeoutFile.Reason==DeferredName.Versions,"dismissal changed resolved review");
    state.Seasons.Remove(placeholder);
    var linkRoot=Directory.CreateDirectory(Local("link-"+skin)).FullName;
    string[] links=[Path.Combine(linkRoot,"混放样例 S02E01.mkv"),Path.Combine(linkRoot,"混放样例 S02E13.mkv")];
    foreach(var path in links)File.WriteAllText(path,Path.GetFileName(path));
    var prior=new MediaFile{Path=Path.Combine(linkRoot,"旧版.mkv"),Position=84};
    var watched=new Episode{Number=13,Files=[prior],PreferredFileId=prior.Id,Watched=true};
    var targetSeason=new Season{Name=mixed.Name,Series=mixed.Series,Number=2,Episodes=[watched]};
    var offset=new FolderBinding(linkRoot,mixed.Id,12);
    state.Seasons.AddRange([mixed,targetSeason]);state.FolderRules.Add(offset);
    var linkPreview=await imports.PreviewLink(links,targetSeason);
    Test("linkPreview",()=>result=ConfirmLink(linkPreview),Key.Enter,"取消");
    Assert(!result&&targetSeason.Episodes.Single()==watched&&watched.Files.Single()==prior&&watched.Watched&&
        prior.Position==84&&watched.PreferredFileId==prior.Id,"link preview changed library");
    prior.Path=links[1];prior.Size=104857600;
    var unknownPreview=await imports.PreviewLink([prior.Path],targetSeason);
    Test("unverifiedLink",()=>result=ConfirmLink(unknownPreview),Key.Enter,"取消");
    Assert(!result&&watched.Files.Single()==prior&&prior.Position==84&&prior.Fingerprint==""&&
        watched.PreferredFileId==prior.Id&&watched.DetachedVersions==null,"cancel changed the unverified version");
    state.FolderRules.Remove(offset);state.Seasons.Remove(mixed);state.Seasons.Remove(targetSeason);
    Test("versions",()=>ManageFiles(demo));
    Test("collection",EditCollection);
    Test("add",AddMenu);
    var fixture=GlyphAudit.Fixture(Local("crop-"+skin+".png"),960,540);
    Test("crop",()=>CopyArt(fixture,true));
    async Task<Window> DuringModal(Action open,Action<Window> interact){
       var current=Application.Current.Windows.OfType<Window>().ToHashSet();
       var visit=Dispatcher.InvokeAsync(()=>{
          var dialog=Application.Current.Windows.OfType<Window>().Single(w=>w.IsVisible&&!current.Contains(w));
          try{
             interact(dialog);
             Assert(!dialog.IsVisible,"button did not dismiss "+dialog.Title);
             return dialog;
          }finally{if(dialog.IsVisible)dialog.Close();}
       },DispatcherPriority.Background);
       open();
       return await visit;
    }
    async Task Interrupt(Action open){
       Button? late=null;
       var interrupted=await DuringModal(open,d=>{
          late=All<Button>(d).First(b=>AutomationProperties.GetName(b) is "确认" or "知道了" or "使用封面" or "开始更新");
          BossHide();
       });
       Assert(!Application.Current.Windows.OfType<Window>().Any(w=>w.IsVisible),"window leaked during boss hide");
       late!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
       var leak=Dispatcher.InvokeAsync(()=>{
          var visible=Application.Current.Windows.OfType<Window>().FirstOrDefault(w=>w.IsVisible);
          visible?.Close();
          return visible!=null;
       },DispatcherPriority.Background);
       Assert(!Confirm("延迟到达的确认请求"),"accepted a new prompt while hidden");
       Assert(!await leak,"late prompt revealed the hidden library");
       RestorePrivacy();
       await Dispatcher.Yield(DispatcherPriority.Background);
       Assert(!Application.Current.Windows.OfType<Window>().Contains(interrupted)&&covered.Count==0,
          "boss restore orphaned a decision: "+interrupted.Title);
    }
    state.Seasons.Add(demo);
    await Interrupt(()=>Delete(demo));
    Assert(state.Seasons.Contains(demo)&&!preparingChange,"interrupted delete was accepted");
    foreach(var caption in new[]{"取消","确认"}){
       await DuringModal(()=>result=Confirm("继续操作？"),d=>Click(d,caption));
       Assert(result==(caption=="确认"),"wrong answer after boss restore");
    }
    await Interrupt(()=>Warn("测试提示"));
    string? image=null;
    await Interrupt(()=>image=CopyArt(fixture,true));
    Assert(image==null,"interrupted crop wrote a cover");
    await DuringModal(()=>image=CopyArt(fixture,true),d=>Click(d,"使用封面"));
    Assert(image!=null&&File.Exists(Local(image)),"crop retry did not save");
    state.Seasons.Remove(demo);
    Test("subject",()=>hub.ShowSubject(demo.Metadata));
    Test("restoreFields",()=>hub.RestoreFields(demo));
    Assert(demo.Name=="片名示例"&&demo.Locked.SetEquals(["Name","Year","Summary"]),"cancelled field restore changed the season");
    state.Seasons.Add(demo);settingsTab="网络与资料";Navigate("设置");UpdateLayout();
    Test("bulk",()=>Click(stage,"补全缺失资料"));
    await Interrupt(()=>Click(stage,"补全缺失资料"));
    state.Seasons.Remove(demo);
    Test("choose",()=>Options(new Season{Name="我的番剧测试"}));
    Test("filter",Filter);
    Test("edit",()=>Edit(new Season{Name="我的番剧测试"}));
    Test("files",()=>ManageFiles(null),Key.None);
    var anchor=new Season{Name="星之路",Series="Hoshi no Michi",BangumiId=101,Metadata=new(){
        Id=101,Name="星之路",Platform="TV",Related=[new(202,"星之路R","续集",true)]}};
    var sequel=new Season{Name="Hoshi no Michi R",Series="Hoshi no Michi R"};
    state.Seasons.AddRange([anchor,sequel]);
    Test("match",()=>hub.Match(sequel));
    Assert(sequel.BangumiId==0&&sequel.SeasonDecision==null,"cancelled match changed the release");
    state.Seasons.Remove(anchor);state.Seasons.Remove(sequel);
    var draft=new Season{Name="未改标题"};
    state.Seasons.Add(draft);
    Task<Window>? child=null;
    var editor=await DuringModal(()=>Edit(draft),d=>{
        All<TextBox>(d).First().Text="保留编辑草稿";
        child=DuringModal(()=>result=Confirm("继续操作？"),_=>BossHide());
    });
    var prompt=await child!;
    Assert(!result&&!editor.IsVisible&&draft.Name=="未改标题","hiding submitted a change");
    RestorePrivacy();
    BossHide(); // Hide again before a queued restoration has a chance to run.
    await Dispatcher.Yield(DispatcherPriority.Background);
    Assert(!editor.IsVisible&&!prompt.IsVisible,"stale restoration leaked a dialog");
    RestorePrivacy();
    await Dispatcher.Yield(DispatcherPriority.Background);
    Assert(editor.IsVisible&&!prompt.IsVisible&&All<TextBox>(editor).First().Text=="保留编辑草稿"&&
        !IsWindowEnabled(new WindowInteropHelper(this).Handle),"restored editor lost draft or modality");
    Click(editor,"保存");
    await Dispatcher.Yield(DispatcherPriority.Background);
    Assert(!editor.IsVisible&&IsWindowEnabled(new WindowInteropHelper(this).Handle)&&
        draft.Name=="保留编辑草稿"&&covered.Count==0,"restored editor save or owner failed");
    Navigate("番剧库");state.Seasons.Remove(draft);
    Log("OK boss modal cancellation and draft restore "+skin);
   }
   Log("PASS");Close();
  }catch(Exception ex){Log("FAIL "+ex);Application.Current.Shutdown(4);}
 }
}
