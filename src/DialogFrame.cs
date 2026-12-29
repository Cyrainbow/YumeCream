using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

namespace AnimeDesk;

/// <summary>Window chrome shared by library, metadata, confirmation and playback dialogs.</summary>
internal static class DialogFrame
{
    const double Radius = Design.Dialog;
    const double HeaderHeight = 58;
    static Brush ColorFor(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    [StructLayout(LayoutKind.Sequential)]
    struct PixelRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo { public int Size; public PixelRect Monitor,Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    struct MinMaxInfo { public System.Drawing.Point Reserved,MaxSize,MaxPosition,MinTrackSize,MaxTrackSize; }
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);

    // The owner may be on a different monitor from SystemParameters.WorkArea.
    static Size WorkSize(Window? window)
    {
        if(window!=null && PresentationSource.FromVisual(window) is HwndSource source){
            var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
            if(GetMonitorInfo(MonitorFromWindow(source.Handle,2),ref info)){
                var dpi=VisualTreeHelper.GetDpi(window);
                return new((info.Work.Right-info.Work.Left)/dpi.DpiScaleX,
                    (info.Work.Bottom-info.Work.Top)/dpi.DpiScaleY);
            }
        }
        return SystemParameters.WorkArea.Size;
    }

    static Button Action(string caption, System.Action click, bool primary=false)
    {
        var button=new Button {
            Content=new SharpText{Text=caption}, Cursor=Cursors.Hand,
            Background=primary ? ColorFor("Accent",Brushes.Black) : ColorFor("Panel",Brushes.White),
            Foreground=primary ? ColorFor("Inverse",Brushes.White) : ColorFor("Text",Brushes.Black),
            BorderBrush=primary ? Brushes.Transparent : ColorFor("Stroke",Brushes.LightGray),
            Padding=new(20,8,20,8),MinHeight=38,MinWidth=84,FontSize=14
        };
        if(Application.Current?.TryFindResource("ActionButton") is Style style)button.Style=style;
        button.Resources["ControlRadius"]=new CornerRadius(primary?Design.Action:Design.Standard);
        AutomationProperties.SetName(button,caption);
        button.Click+=(_,_)=>click();
        return button;
    }

    // A modal WPF window disables its owner, so clicks outside it would never
    // reach the library. Non-destructive pickers share one shield on the owner.
    // Editors and confirmation prompts keep their normal ShowDialog semantics.
    static readonly DependencyProperty FlyoutProperty = DependencyProperty.RegisterAttached(
        "Flyout",typeof(Window),typeof(DialogFrame));

    internal static Window? GetFlyout(Window owner)=>(Window?)owner.GetValue(FlyoutProperty);

    // Hiding ends WPF's ShowDialog call. A decision must be cancelled with
    // its caller, whereas an editor owns its draft and can resume separately.
    static readonly DependencyProperty DecisionProperty = DependencyProperty.RegisterAttached(
        "Decision",typeof(bool),typeof(DialogFrame));
    static readonly DependencyProperty PrivacyProperty = DependencyProperty.RegisterAttached(
        "Privacy",typeof(bool),typeof(DialogFrame));

    internal static void SetPrivacy(Window owner,bool hidden)=>owner.SetValue(PrivacyProperty,hidden);

    internal static bool ShowDecision(Window dialog)
    {
        // A late callback (e.g. a failed backup) must not expose a hidden library.
        if(Application.Current?.MainWindow?.GetValue(PrivacyProperty) is true){dialog.Close();return false;}
        dialog.SetValue(DecisionProperty,true);
        return dialog.ShowDialog()==true;
    }

    internal static void Answer(Window dialog,bool accepted)
    {
        // A queued click can outlive the modal call, even after Close.
        if(!dialog.IsVisible||dialog.GetValue(DecisionProperty) is not true)return;
        dialog.ClearValue(DecisionProperty);
        dialog.DialogResult=accepted;
    }

    internal static bool CancelDecision(Window dialog)
    {
        if(dialog.GetValue(DecisionProperty) is not true)return false;
        dialog.ClearValue(DecisionProperty);
        dialog.Close();
        // Font installation can defer Close while cancelling an active download.
        if(dialog.IsVisible)dialog.Hide();
        return true;
    }

    internal static void ShowFlyout(Window dialog, System.Action? afterClose=null)
    {
        if(dialog.Owner is not {Content:Grid stage} owner){
            dialog.ShowDialog();
            afterClose?.Invoke();
            return;
        }
        if(!owner.IsVisible || GetFlyout(owner)!=null){dialog.Close();return;}
        var shield=new Grid{Background=Brushes.Transparent};
        WindowChrome.SetIsHitTestVisibleInChrome(shield,true);
        Panel.SetZIndex(shield,int.MaxValue);
        // Some tiles act directly on MouseLeftButtonUp. Keep the shield
        // through release, including a long press or a drag across the window.
        bool outsidePress=false;
        shield.MouseDown+=(_,e)=>{
            e.Handled=true;
            if(e.ChangedButton==MouseButton.Left){outsidePress=true;shield.CaptureMouse();}
        };
        shield.MouseUp+=(_,e)=>{
            e.Handled=true;
            if(e.ChangedButton!=MouseButton.Left || !outsidePress)return;
            outsidePress=false;
            if(shield.IsMouseCaptured)shield.ReleaseMouseCapture();
            dialog.Close();
        };
        shield.MouseWheel+=(_,e)=>e.Handled=true;
        void OwnerVisible(object sender,DependencyPropertyChangedEventArgs e){
            if(!owner.IsVisible && dialog.IsVisible)dialog.Close();
        }
        void Release(){
            owner.IsVisibleChanged-=OwnerVisible;
            if(shield.IsMouseCaptured)shield.ReleaseMouseCapture();
            stage.Children.Remove(shield);
            if(GetFlyout(owner)==dialog)owner.ClearValue(FlyoutProperty);
        }
        owner.SetValue(FlyoutProperty,dialog);
        owner.IsVisibleChanged+=OwnerVisible;
        stage.Children.Add(shield);
        dialog.Closed+=(_,_)=>{
            Release();
            afterClose?.Invoke();
        };
        try{dialog.Show();}
        catch{Release();throw;}
    }

    public static void Apply(Window win)
    {
        var surface=win.Background??ColorFor("Raised",Brushes.White);
        win.WindowStyle=WindowStyle.None;
        win.AllowsTransparency=true;
        win.Background=Brushes.Transparent;
        win.Foreground=ColorFor("Text",Brushes.Black);
        win.FontSize=15;
        Design.Apply(win);
        var scale=Design.Zoom;
        var autoHeight=win.SizeToContent==SizeToContent.Height;
        var width=win.Width*scale;
        var height=win.Height*scale;
        var minWidth=win.MinWidth*scale;
        var minHeight=win.MinHeight*scale;
        var maxHeight=win.MaxHeight*scale;
        void Fit(Size work,bool initial)
        {
            var availableWidth=Math.Max(1,Math.Floor(work.Width-30));
            var availableHeight=Math.Max(1,Math.Floor(work.Height-30));
            win.MinWidth=Math.Min(minWidth,availableWidth);
            win.MinHeight=Math.Min(minHeight,availableHeight);
            if(autoHeight)win.MaxHeight=Math.Min(maxHeight,Math.Floor(work.Height*.91));
            if(win.WindowState!=WindowState.Normal)return;
            win.Width=Math.Min(initial||autoHeight?width:win.Width,availableWidth);
            if(!autoHeight)win.Height=Math.Min(initial?height:win.Height,availableHeight);
        }
        Fit(WorkSize(win.Owner),true);
        var canResize=win.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;
        WindowChrome.SetWindowChrome(win,new WindowChrome {
            CaptionHeight=HeaderHeight*scale-(canResize?6:0), ResizeBorderThickness=new(canResize?6:0),
            GlassFrameThickness=new(0),CornerRadius=new(0),UseAeroCaptionButtons=false
        });
        win.PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.Escape)return;
            var node=Keyboard.FocusedElement as DependencyObject;
            while(node!=null){
                if(node is ComboBox {IsDropDownOpen:true} ||
                    ItemsControl.ItemsControlFromItemContainer(node) is ComboBox {IsDropDownOpen:true})return;
                node=LogicalTreeHelper.GetParent(node)??(node is Visual?VisualTreeHelper.GetParent(node):null);
            }
            e.Handled=true;
            win.Close();
        };
        nint RespectTaskbar(nint hwnd,int msg,nint wParam,nint lParam,ref bool handled)
        {
            const int WM_GETMINMAXINFO=0x24;
            if(msg!=WM_GETMINMAXINFO)return 0;
            var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
            if(!GetMonitorInfo(MonitorFromWindow(hwnd,2),ref info))return 0;
            var limits=Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var area=info.Work;
            limits.MaxPosition=new(area.Left-info.Monitor.Left,area.Top-info.Monitor.Top);
            limits.MaxSize=new(area.Right-area.Left,area.Bottom-area.Top);
            var dpi=VisualTreeHelper.GetDpi(win);
            limits.MinTrackSize=new((int)Math.Ceiling(win.MinWidth*dpi.DpiScaleX),(int)Math.Ceiling(win.MinHeight*dpi.DpiScaleY));
            Marshal.StructureToPtr(limits,lParam,false);
            handled=true;
            return 0;
        }
        // Factories may populate Content after creating the dialog. Build its
        // header before WPF's first layout, leaving each caller's body intact.
        win.SourceInitialized+=(_,_)=>{
            if(canResize && PresentationSource.FromVisual(win) is HwndSource source)source.AddHook(RespectTaskbar);
            if(win.Content is not UIElement content)return;
            win.Content=null;
            var layout=new DockPanel();
            Design.ApplyZoom(layout,scale);
            // Constrain the body in its own logical coordinates. The title and
            // confirmation actions stay visible while a long form scrolls.
            void LimitBody()
            {
                if(!autoHeight)return;
                layout.MaxHeight=Math.Floor(win.MaxHeight/scale);
                if(content is ScrollViewer form)form.MaxHeight=Math.Max(0,layout.MaxHeight-HeaderHeight);
            }
            LimitBody();
            win.DpiChanged+=(_,_)=>{Fit(WorkSize(win),false);LimitBody();};
            var header=new DockPanel{Height=HeaderHeight,Margin=new(24,0,14,0)};
            DockPanel.SetDock(header,Dock.Top);
            var system=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(system,Dock.Right);
            WindowChrome.SetIsHitTestVisibleInChrome(system,true);
            Button CaptionButton(string name,string glyph,System.Action action)
            {
                var button=Action(name,action);
                button.Content=new TextBlock{Text=glyph,FontFamily=Design.Icons,FontSize=12};
                button.ToolTip=name;
                button.Width=button.Height=button.MinWidth=button.MinHeight=32;
                button.Margin=new(2,0,0,0);
                button.Padding=new(0);
                button.BorderBrush=button.Background=Brushes.Transparent;
                system.Children.Add(button);
                return button;
            }
            Button? zoom=null;
            if(win.ResizeMode!=ResizeMode.NoResize)
                CaptionButton("最小化","\uE921",()=>win.WindowState=WindowState.Minimized);
            if(canResize)
                zoom=CaptionButton("最大化或还原","\uE922",()=>win.WindowState=win.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized);
            CaptionButton("关闭","\uE8BB",win.Close);
            header.Children.Add(system);
            var titleText=new SharpText{
                Text=win.Title, ToolTip=win.Title, FontSize=19,
                LineHeight=Design.Leading(19,false),
                VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis,
                Margin=new(0,0,12,0)
            };
            Design.ApplyWeight(titleText,19,true);
            header.Children.Add(titleText);
            layout.Children.Add(header);
            layout.Children.Add(content);
            var rim=new SoftBorder{BorderBrush=ColorFor("Stroke",Brushes.LightGray),BorderThickness=new(1),IsHitTestVisible=false};
            var frame=new Grid{Background=surface};
            frame.Children.Add(layout);
            frame.Children.Add(rim);
            void Shape()
            {
                if(win.WindowState==WindowState.Minimized)return;
                bool rounded=win.WindowState==WindowState.Normal;
                frame.Clip=rounded?SoftBorder.Outline(frame.RenderSize,Radius):null;
                rim.CornerRadius=new(Radius);
                rim.Visibility=rounded?Visibility.Visible:Visibility.Collapsed;
                if(zoom?.Content is TextBlock icon)icon.Text=rounded?"\uE922":"\uE923";
            }
            frame.SizeChanged+=(_,_)=>Shape();
            win.StateChanged+=(_,_)=>Shape();
            win.Content=frame;
        };
    }

    public static bool Confirm(Window? owner,string message,string title="请确认") => Show(owner,message,title,true);
    public static void Alert(Window? owner,string message,string title="提示") => Show(owner,message,title,false);

    static bool Show(Window? owner,string message,string title,bool confirm)
    {
        owner??=Application.Current?.Windows.OfType<Window>().FirstOrDefault(x=>x.IsActive);
        var dlg=new Window{
            Title=title,Width=456,
            SizeToContent=SizeToContent.Height, ResizeMode=ResizeMode.NoResize,
            ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterScreen,
            Background=ColorFor("Raised",Brushes.White)
        };
        if(owner?.IsVisible==true){
            dlg.Owner=owner;
            dlg.WindowStartupLocation=WindowStartupLocation.CenterOwner;
        }
        Apply(dlg);
        var body=new DockPanel{Margin=new(24,0,24,22)};
        var text=new ScrollViewer {
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            Content=new SharpText{
                Text=message,FontSize=15,LineHeight=Design.Leading(15,true),TextWrapping=TextWrapping.Wrap,
                Foreground=ColorFor("Text",Brushes.Black),Margin=new(0,3,6,0)
            }
        };
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(0,22,0,0)};
        var accept=Action(confirm?"确认":"知道了",()=>Answer(dlg,true),true);
        var initial=accept;
        if(confirm){
            initial=Action("取消",()=>Answer(dlg,false));
            initial.Margin=new(0,0,10,0);
            actions.Children.Add(initial);
        }
        initial.IsDefault=true;
        actions.Children.Add(accept);
        DockPanel.SetDock(actions,Dock.Bottom);
        body.Children.Add(actions);
        body.Children.Add(text);
        dlg.Content=body;
        dlg.Loaded+=(_,_)=>initial.Focus();
        return ShowDecision(dlg);
    }
}
