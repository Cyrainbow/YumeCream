namespace AnimeDesk;

// Cross-page navigation and view state have no dependency on window controls.
internal sealed class NavigationState
{
    internal string Page {get;private set;}="首页";
    internal Season? Detail {get;private set;}
    internal string Tab {get;set;}="剧集";
    internal string Kind {get;set;}="正片";
    internal string Query {get;set;}="";
    internal string HistoryQuery {get;set;}="";
    internal int HistoryLimit {get;set;}=40;
    internal int ShelfLimit {get;set;}
    internal int Intent {get;private set;}
    double offset;

    internal void Initialize(string page)=>Page=page;
    internal int NextIntent()=>++Intent;
    internal void Navigate(string page)
    {
        NextIntent();
        if(page!=Page){
            Query=HistoryQuery="";
            HistoryLimit=40;
            ShelfLimit=0;
        }
        Page=page;
        Detail=null;
        offset=0;
    }

    internal void Open(Season season,string tab,double scroll)
    {
        NextIntent();
        if(Detail==null)offset=scroll;
        Detail=season;
        Tab=tab;
        Kind="正片";
    }

    internal double Back()
    {
        NextIntent();
        Detail=null;
        return offset;
    }
}
