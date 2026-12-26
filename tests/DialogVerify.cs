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
 static IEnumerable<T> All<T>(DependencyObject element)where T:DependencyObject {
    if(element is T row)yield return row;
    for(int i=0;i<VisualTreeHelper.GetChildrenCount(element);i++)foreach(var e in All<T>(VisualTreeHelper.GetChild(element,i)))yield return e;
 }
 async Task Verify(){
  void Log(string line)=>File.AppendAllText(Local("verify.log"),line+"\n");
  void Assert(bool ok,string label){if(!ok)throw new InvalidOperationException(label);}
  void Click(DependencyObject node,string name)=>All<Button>(node).First(b=>AutomationProperties.GetName(b)==name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  try {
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
       Window? target=null;
       bool seen=false;
       Exception? error=null;
       var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(name=="search"?340:190)};
       timer.Tick+=(_,_)=>{
         if(seen){timer.Stop();if(target?.IsVisible==true){target.Close();error=new Exception("keyboard action timed out");}return;}
         seen=true;
         try{
           target=Application.Current.Windows.OfType<Window>().First(w=>w!=this&&w.IsVisible);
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
    Test("versions",()=>ManageFiles(demo));
    Test("collection",EditCollection);
    Test("add",AddMenu);
    var fixture=GlyphAudit.Fixture(Local("crop-"+skin+".png"),960,540);
    Test("crop",()=>CopyArt(fixture,true));
    Test("subject",()=>typeof(MetadataHub).GetMethod("ShowSubject",System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(hub,[demo.Metadata]));
    Test("restoreFields",()=>typeof(MetadataHub).GetMethod("RestoreFields",System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(hub,[demo]));
    state.Seasons.Add(demo);settingsTab="网络与资料";Navigate("设置");UpdateLayout();
    Test("bulk",()=>Click(stage,"补全缺失资料"));
    state.Seasons.Remove(demo);
    Test("choose",()=>Options(new Season{Name="我的番剧测试"}));
    Test("filter",Filter);
    Test("edit",()=>Edit(new Season{Name="我的番剧测试"}));
    Test("files",()=>ManageFiles(null),Key.None);
    Test("match",()=>hub.Match(new Season{Name="我的番剧测试",Number=1}));
   }
   Log("PASS");Close();
  }catch(Exception ex){Log("FAIL "+ex);Application.Current.Shutdown(4);}
 }
}


