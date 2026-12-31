using System.Windows;

namespace AnimeDesk;

// Rows describe the full scroll extent, but only a short interval gets WPF controls.
internal sealed class GalleryRows
{
    const double Gap=7;
    readonly List<(int Start,int End,double Bottom)> rows=[];
    internal Rect[] Bounds {get;private set;}=[];
    internal Dictionary<int,double> Headers {get;}=[];
    internal double Height {get;private set;}

    internal void Arrange(IReadOnlyList<GalleryTile> tiles,Dictionary<string,double> ratios,double width,double target)
    {
        rows.Clear();
        Headers.Clear();
        if(Bounds.Length!=tiles.Count)Bounds=new Rect[tiles.Count];
        double Ratio(int i)
        {
            var tile=tiles[i];
            var aspect=ratios.GetValueOrDefault(tile.Id,tile.Aspect);
            return double.IsFinite(aspect)&&aspect>0?Math.Clamp(aspect,.25,5):16d/9;
        }
        double y=0;
        for(int i=0;i<tiles.Count;){
            var section=tiles[i].SectionKey;
            if((i==0||tiles[i-1].SectionKey!=section)&&tiles[i].Section.Length!=0){
                if(i>0)y+=14;
                Headers[i]=y;
                y+=40;
            }
            int start=i;
            double sum=0;
            do{
                sum+=Ratio(i);
                i++;
            }while(i<tiles.Count&&tiles[i].SectionKey==section&&sum*target+(i-start-1)*Gap<width);
            double h=Math.Min(target,Math.Max(1,width-(i-start-1)*Gap)/sum),x=0;
            for(int j=start;j<i;j++){
                double w=Ratio(j)*h;
                Bounds[j]=new(x,y,w,h);
                x+=w+Gap;
            }
            y+=h+Gap;
            rows.Add((start,i,y));
        }
        Height=y+8;
    }

    internal (int Start,int End) Range(double top,double bottom)
    {
        int lo=0,hi=rows.Count;
        while(lo<hi){
            int mid=(lo+hi)/2;
            if(rows[mid].Bottom<top)lo=mid+1;else hi=mid;
        }
        if(lo==rows.Count)return (Bounds.Length,Bounds.Length);
        int last=lo;
        while(last+1<rows.Count&&rows[last].Bottom<bottom)last++;
        return (rows[lo].Start,rows[last].End);
    }

    internal int Adjacent(int index,int direction)
    {
        if(index<0||index>=Bounds.Length)return index;
        var cell=Bounds[index];
        var (start,end)=Range(cell.Top+1,cell.Top+1);
        int neighbor=direction<0?start-1:end;
        if(neighbor<0||neighbor>=Bounds.Length)return index;
        var target=Bounds[neighbor];
        var (first,last)=Range(target.Top+1,target.Top+1);
        double center=cell.Left+cell.Width/2;
        for(int i=first;i<last;i++)if(Bounds[i].Right>=center)return i;
        return last-1;
    }
}

internal sealed class GallerySelection
{
    readonly HashSet<string> ids=[];
    internal IReadOnlySet<string> Ids=>ids;
    int anchor=-1;

    internal void Reset(IReadOnlyList<GalleryTile> tiles,bool clear)
    {
        anchor=-1;
        if(clear)ids.Clear();
        else if(ids.Count>0)ids.IntersectWith(tiles.Select(t=>t.Id));
    }

    internal void Choose(IReadOnlyList<GalleryTile> tiles,int index,bool extend,bool additive)
    {
        if(extend&&anchor>=0){
            if(!additive)ids.Clear();
            for(int j=Math.Min(anchor,index);j<=Math.Max(anchor,index);j++)ids.Add(tiles[j].Id);
        }else{
            if(!ids.Add(tiles[index].Id))ids.Remove(tiles[index].Id);
            anchor=index;
        }
    }

    internal void Box(IReadOnlyList<GalleryTile> tiles,GalleryRows rows,Rect box,string[] keep)
    {
        ids.Clear();
        ids.UnionWith(keep);
        var (start,end)=rows.Range(box.Top,box.Bottom);
        for(int j=start;j<end;j++)if(rows.Bounds[j].IntersectsWith(box))ids.Add(tiles[j].Id);
        anchor=-1;
    }
}
