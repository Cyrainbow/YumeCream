using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using static AnimeDesk.Ui;

namespace AnimeDesk;

internal sealed class GalleryWall : Grid,IDisposable
{
    readonly GalleryThumbnails images;
    readonly Canvas surface=new(){Background=Brushes.Transparent,VerticalAlignment=VerticalAlignment.Top};
    readonly ScrollViewer scroll;
    readonly GalleryRows rows=new();
    readonly GallerySelection selection=new();
    readonly Dictionary<int,Cell> cells=[];
    readonly Dictionary<string,double> ratios=[];
    readonly Border box=new(){Background=B("Selected"),BorderBrush=B("Focus"),BorderThickness=new(1),IsHitTestVisible=false};
    IReadOnlyList<GalleryTile> tiles=[];
    bool blurred,disposed,queued,unloaded;
    double height=168;
    int pressed=-1,cursor=-1;
    Point start;
    string[] keep=[];

    internal event Action? SelectionChanged;
    internal event Action<GalleryTile>? Open,More;
    internal IReadOnlySet<string> Selected=>selection.Ids;
    internal int Pending {get;private set;}
    internal long CacheBytes=>images.Bytes;

    internal GalleryWall(string cacheDirectory)
    {
        Focusable=true;
        images=new(cacheDirectory);
        scroll=Scroll(surface);
        scroll.Focusable=false;
        Children.Add(scroll);
        scroll.ScrollChanged+=(_,e)=>{
            if(e.ViewportWidthChange!=0)Layout(false);else Realize();
        };
        SizeChanged+=(_,_)=>Layout(false);
        surface.MouseLeftButtonDown+=Down;
        surface.MouseMove+=Move;
        surface.MouseLeftButtonUp+=Up;
        surface.LostMouseCapture+=(_,_)=>EndDrag();
        PreviewKeyDown+=Keys;
        IsKeyboardFocusWithinChanged+=(_,_)=>PaintSelection();
        Unloaded+=(_,_)=>{unloaded=true;ReleaseCells();};
        Loaded+=(_,_)=>{unloaded=false;Layout(false);};
    }

    internal double TileHeight
    {
        get=>height;
        set{height=Math.Clamp(value,72,500);Layout(true);}
    }

    internal void Show(IReadOnlyList<GalleryTile> tiles,bool blurred,double height=168,bool reset=false)
    {
        if(disposed)return;
        ReleaseCells();
        var count=Selected.Count;
        if(reset){ratios.Clear();cursor=-1;}
        if(cursor>=tiles.Count)cursor=-1;
        this.tiles=tiles;
        this.blurred=blurred;
        this.height=Math.Clamp(height,72,500);
        selection.Reset(tiles,reset);
        if(reset)scroll.ScrollToTop();
        Layout(false);
        if(Selected.Count!=count)SelectionChanged?.Invoke();
    }

    internal FrameworkElement? Thumbnail(string tileId)=>cells.Values.FirstOrDefault(c=>c.Tile.Id==tileId)?.Photo;
    internal Task ClearCacheAsync()=>images.ClearAsync();

    void Layout(bool anchor)
    {
        if(disposed||unloaded||ActualWidth<=0)return;
        int index=rows.Range(scroll.VerticalOffset,scroll.VerticalOffset).Start;
        double offset=anchor&&index<rows.Bounds.Length?scroll.VerticalOffset-rows.Bounds[index].Top:0;
        double width=scroll.ViewportWidth>0?scroll.ViewportWidth:ActualWidth;
        rows.Arrange(tiles,ratios,width,height);
        surface.Height=rows.Height;
        if(anchor&&scroll.VerticalOffset>0&&index<rows.Bounds.Length){
            if(scroll.VerticalOffset>=scroll.ScrollableHeight-1)scroll.ScrollToBottom();
            else if(Math.Abs(rows.Bounds[index].Top+offset-scroll.VerticalOffset)>1)
                scroll.ScrollToVerticalOffset(Math.Max(0,rows.Bounds[index].Top+offset));
        }
        Realize();
    }

    void Realize()
    {
        if(disposed||unloaded||rows.Bounds.Length!=tiles.Count)return;
        double top=scroll.VerticalOffset;
        double bottom=top+(scroll.ViewportHeight>0?scroll.ViewportHeight:ActualHeight);
        var (first,last)=rows.Range(top-height,bottom+height);
        foreach(var i in cells.Keys.Where(i=>i<first||i>=last).ToArray()){
            cells[i].Remove(surface);
            cells.Remove(i);
        }
        for(int i=first;i<last;i++){
            if(!cells.TryGetValue(i,out var cell)){
                var item=tiles[i];
                var photo=new Image{Stretch=blurred?Stretch.Fill:Stretch.Uniform,IsHitTestVisible=false};
                var body=new Grid{Background=B("Cover"),Cursor=Cursors.Hand,Tag=i};
                body.Children.Add(photo);
                var mark=new SoftBorder{CornerRadius=new(Design.Action),IsHitTestVisible=false,
                    BorderThickness=new(3),BorderBrush=B("Accent"),Background=B("Selected")};
                body.Children.Add(mark);
                if(item.Favorite||item.Versions.Count>1){
                    var label=(item.Favorite?"★ ":"")+(item.Versions.Count>1?item.Versions.Count.ToString():"");
                    body.Children.Add(Ui.Panel(Txt(label.Trim(),12,"#FFFFFF"),Design.Small,5,"#9B161616")
                        .Pad(7,7,7,7).LeftAlign().AtTop());
                }
                body.MouseRightButtonUp+=(_,e)=>{e.Handled=true;Options(item);};
                AddHover(body,item);
                var header=rows.Headers.ContainsKey(i)?Txt(item.Section,Design.SectionTitle,"Text",true):null;
                if(header!=null)surface.Children.Add(header);
                surface.Children.Add(body);
                cells[i]=cell=new(item,body,photo,mark,header);
                cell.Mark(Selected.Contains(item.Id),i==cursor&&IsKeyboardFocused);
                _=LoadAsync(cell);
            }
            var rect=rows.Bounds[i];
            Place(cell.Body,rect);
            cell.Body.Clip=SoftBorder.Outline(rect.Size,Design.Action);
            if(cell.Header!=null){
                Canvas.SetTop(cell.Header,rows.Headers[i]);
                cell.Header.Width=Math.Max(1,ActualWidth-24);
            }
        }
    }

    static void Place(FrameworkElement view,Rect rect)
    {
        Canvas.SetLeft(view,rect.Left);
        Canvas.SetTop(view,rect.Top);
        view.Width=rect.Width;
        view.Height=rect.Height;
    }

    void Options(GalleryTile item)
    {
        if(blurred)Open?.Invoke(item);
        else More?.Invoke(item);
    }

    void AddHover(Grid body,GalleryTile item)
    {
        FrameworkElement? hover=null;
        body.MouseEnter+=(_,_)=>{
            if(hover==null){
                var button=Btn("",()=>Options(item),"\uE712","ghost","图片选项");
                button.Focusable=false;
                var caption=Txt(blurred?"":item.Versions[0].Caption,13,"#FFFFFF").Pad(10,0,0,0);
                hover=Ui.Panel(Pair(caption,button),0,2,"#AB161616").AtBottom();
                hover.Opacity=0;
                body.Children.Add(hover);
            }
            Fade(hover,1);
        };
        body.MouseLeave+=(_,_)=>{if(hover!=null)Fade(hover,0);};
    }

    async Task LoadAsync(Cell cell)
    {
        Pending++;
        var token=cell.Work.Token;
        try{
            var source=await images.LoadAsync(cell.Tile.Versions[0],blurred,token);
            if(disposed||token.IsCancellationRequested)return;
            if(source==null){
                cell.Body.Children.Insert(1,Txt("图片不可用",13,"Muted").Center());
                return;
            }
            cell.Photo.Source=source.Pixels;
            double aspect=(double)source.Width/source.Height;
            if(Math.Abs(ratios.GetValueOrDefault(cell.Tile.Id,cell.Tile.Aspect)-aspect)<.001)return;
            ratios[cell.Tile.Id]=aspect;
            if(queued)return;
            queued=true;
            await Dispatcher.Yield(DispatcherPriority.Background);
            queued=false;
            Layout(true);
        }finally{Pending--;}
    }

    void Down(object sender,MouseButtonEventArgs e)
    {
        if(disposed)return;
        var node=e.OriginalSource as DependencyObject;
        while(node!=null&&node!=surface){
            if(node is Button)return;
            if(node is Grid {Tag:int index}){
                pressed=index;
                break;
            }
            node=VisualTreeHelper.GetParent(node);
        }
        cursor=pressed;
        Focus();
        PaintSelection();
        start=e.GetPosition(surface);
        keep=Keyboard.Modifiers.HasFlag(ModifierKeys.Control)?Selected.ToArray():[];
        surface.CaptureMouse();
        e.Handled=true;
    }

    void Move(object sender,MouseEventArgs e)
    {
        if(!surface.IsMouseCaptured||e.LeftButton!=MouseButtonState.Pressed)return;
        var now=e.GetPosition(surface);
        if(Math.Abs(now.X-start.X)<SystemParameters.MinimumHorizontalDragDistance&&
            Math.Abs(now.Y-start.Y)<SystemParameters.MinimumVerticalDragDistance)return;
        if(pressed>=0){
            var tile=tiles[pressed];
            EndDrag();
            if(blurred)return;
            try{
                var path=tile.Versions[0].Resolve();
                if(!File.Exists(path))return;
                var data=new DataObject();
                data.SetData(DataFormats.FileDrop,new[]{path});
                data.SetData("YumeCream.Gallery.Export","1");
                DragDrop.DoDragDrop(this,data,DragDropEffects.Copy);
            }catch(Exception){/* Source unavailable or drag refused by the desktop. */}
            return;
        }
        if(box.Parent==null){
            System.Windows.Controls.Panel.SetZIndex(box,1);
            surface.Children.Add(box);
        }
        var rect=new Rect(start,now);
        Place(box,rect);
        var before=Selected.ToArray();
        selection.Box(tiles,rows,rect,keep);
        if(!Selected.SetEquals(before))Changed();
    }

    void Up(object sender,MouseButtonEventArgs e)
    {
        if(!surface.IsMouseCaptured)return;
        e.Handled=true;
        int index=pressed;
        bool boxed=box.Parent!=null;
        EndDrag();
        if(index<0){if(!boxed)ClearSelection();return;}
        bool shift=Keyboard.Modifiers.HasFlag(ModifierKeys.Shift),ctrl=Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if(!ctrl&&!shift&&Selected.Count==0)Open?.Invoke(tiles[index]);
        else{
            selection.Choose(tiles,index,shift,ctrl);
            Changed();
        }
    }

    void EndDrag()
    {
        pressed=-1;
        keep=[];
        surface.Children.Remove(box);
        if(surface.IsMouseCaptured)surface.ReleaseMouseCapture();
    }

    internal void ClearSelection()
    {
        selection.Reset(tiles,true);
        Changed();
    }

    void Keys(object sender,KeyEventArgs e)
    {
        if(disposed||tiles.Count==0)return;
        if(cursor<0)cursor=Math.Min(tiles.Count-1,rows.Range(scroll.VerticalOffset,scroll.VerticalOffset).Start);
        switch(e.Key){
            case Key.Escape when Selected.Count>0:ClearSelection();break;
            case Key.Space:selection.Choose(tiles,cursor,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift),false);Changed();break;
            case Key.Enter:Open?.Invoke(tiles[cursor]);break;
            case Key.Apps:Options(tiles[cursor]);break;
            case Key.Home:cursor=0;break;
            case Key.End:cursor=tiles.Count-1;break;
            case Key.Left:cursor=Math.Max(0,cursor-1);break;
            case Key.Right:cursor=Math.Min(tiles.Count-1,cursor+1);break;
            case Key.Up:cursor=rows.Adjacent(cursor,-1);break;
            case Key.Down:cursor=rows.Adjacent(cursor,1);break;
            default:return;
        }
        if(cursor>=0&&cursor<rows.Bounds.Length){
            var rect=rows.Bounds[cursor];
            if(rect.Top<scroll.VerticalOffset)scroll.ScrollToVerticalOffset(rect.Top);
            else if(rect.Bottom>scroll.VerticalOffset+scroll.ViewportHeight)
                scroll.ScrollToVerticalOffset(rect.Bottom-scroll.ViewportHeight);
            PaintSelection();
        }
        e.Handled=true;
    }

    void PaintSelection()
    {
        foreach(var (index,cell) in cells)cell.Mark(Selected.Contains(cell.Tile.Id),index==cursor&&IsKeyboardFocused);
    }

    void Changed()
    {
        PaintSelection();
        SelectionChanged?.Invoke();
    }

    void ReleaseCells()
    {
        EndDrag();
        foreach(var cell in cells.Values)cell.Remove(surface);
        cells.Clear();
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        ReleaseCells();
        images.Dispose();
        tiles=[];
        ratios.Clear();
    }

    sealed record Cell(GalleryTile Tile,Grid Body,Image Photo,SoftBorder Outline,SharpText? Header)
    {
        internal CancellationTokenSource Work {get;}=new();
        internal void Mark(bool selected,bool focused)
        {
            Outline.Visibility=selected||focused?Visibility.Visible:Visibility.Collapsed;
            if(!selected&&!focused)return;
            Outline.Background=selected?B("Selected"):Brushes.Transparent;
            Outline.BorderThickness=new(selected?3:1);
        }
        internal void Remove(Canvas surface)
        {
            Work.Cancel();
            Work.Dispose();
            Photo.Source=null;
            surface.Children.Remove(Body);
            if(Header!=null)surface.Children.Remove(Header);
        }
    }
}
