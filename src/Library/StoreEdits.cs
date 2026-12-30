using System.Text.Json;

namespace AnimeDesk;

public sealed partial class Store
{
    // Use a separate read-only connection so no repair or update happens on a check.
    internal (int Seasons,int History,int Pending,int Unavailable) CheckRecords()
    {
        using var connection=Open(System.IO.Path.Combine(root,DbName),Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly);
        Execute(connection,"BEGIN DEFERRED;");
        CheckIntegrity(connection);
        var library=Decode(Rows(connection));
        int pending=0,unavailable=0;
        foreach(var season in library.Seasons)
            foreach(var ep in season.Episodes)
                foreach(var file in ep.Files){
                    if(file.Pending)pending++;
                    if(file.Problem!="")unavailable++;
                }
        return (library.Seasons.Count,library.History.Count,pending,unavailable);
    }

    // Small edits share the same transaction and post-commit cache as full saves.
    // Import, removal, backup and exit still reconcile every aggregate.
    internal void SaveEdits(LibraryState state,IEnumerable<Season> edits)
    {
        EnterWrite();
        try{
            saved??=Rows(db);
            if(!saved.ContainsKey(("library","main"))){Save(state);return;}
            var rows=new Dictionary<(string,string),string>{
                [("library","main")]=JsonSerializer.Serialize(state,HeaderOptions)
            };
            foreach(var season in edits){
                if(!state.Seasons.Contains(season))continue;
                if(!saved.ContainsKey(("season",season.Id))){Save(state);return;}
                rows[("season",season.Id)]=JsonSerializer.Serialize(season);
            }
            // A season edit serializes live positions and counters too. Include
            // the matching sessions in that transaction, even between playback
            // checkpoints. Never publish another season's unfinished edits.
            if(rows.Count>1)
                foreach(var session in state.History)
                    if(rows.ContainsKey(("season",session.SeasonId)))
                        rows.Add(("session",session.Id),JsonSerializer.Serialize(session));
            WriteRows(rows,full:false);
        }finally{Monitor.Exit(sync);}
    }
}
