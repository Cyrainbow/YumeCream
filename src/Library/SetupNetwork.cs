using System.IO;
using Microsoft.Data.Sqlite;

namespace AnimeDesk;

public sealed partial class Store
{
    // The optional setup action runs before Shell exists. Read just the three
    // connection options on upgrades so setup cannot bypass offline or proxy mode.
    internal static Settings SetupNetwork(string root)
    {
        try{return ReadSetupNetwork(root);}
        catch(SqliteException ex){throw new IOException("无法安全读取网络偏好。",ex);}
    }

    static Settings ReadSetupNetwork(string root)
    {
        if(File.Exists(Path.Combine(root,".restore-pending.json")))return new(){Offline=true};
        string file=Path.Combine(root,DbName);
        if(!File.Exists(file))return new();
        using var connection=Open(file,SqliteOpenMode.ReadOnly);
        using var query=connection.CreateCommand();
        query.CommandText="""
            SELECT json_extract(payload,'$.Prefs.Offline'),
                   json_extract(payload,'$.Prefs.ProxyMode'),
                   json_extract(payload,'$.Prefs.ProxyEndpoint')
            FROM records WHERE kind='library' AND id='main'
            """;
        using var row=query.ExecuteReader();
        if(!row.Read()||row.GetValue(0) is not 0L||row.GetValue(1) is not string mode)return new(){Offline=true};
        return new(){ProxyMode=mode,ProxyEndpoint=row.GetValue(2) as string??""};
    }
}
