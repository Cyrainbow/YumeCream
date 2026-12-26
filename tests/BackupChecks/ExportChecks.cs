using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using AnimeDesk;

internal static class ExportChecks
{
    public static void Run(string output)
    {
        var root=Directory.CreateDirectory(Path.Combine(output,"exports-"+Guid.NewGuid().ToString("N"))).FullName;
        Console.WriteLine(root);
        const string privateRoot=@"C:\private-library-fixture";
        const string opinion="私密长评：字面 _x0041_ 和分页\f回车\r";
        var season=new Season{Series="@系列",Name="潮声, \"来信\"\r\n续",Number=2,Year=2026,Review=opinion,Draft="只供本人编辑",
            Rating=9,Status="看完",Episodes=[new(){Watched=true,Files=[new(){Path=Path.Combine(privateRoot,"episode.mkv")}]}]};
        var state=new LibraryState{Seasons=[season],Roots=[privateRoot],History=[new(){Id="private-session",Seconds=42}],
            Captures=[new(){Path=Path.Combine(privateRoot,"capture.png")}],Prefs=new(){BackupFolder=privateRoot}};
        foreach(var ext in new[]{"json","csv","xlsx","md","txt"}){
            var path=Path.Combine(root,"result."+ext);
            File.WriteAllText(path,"original fixture bytes");
            var original=File.ReadAllBytes(path);
            using(var locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                ExpectFailure(()=>Store.Export(state,path),e=>e is IOException or UnauthorizedAccessException);
            Assert(original.SequenceEqual(File.ReadAllBytes(path)),$"Locked destination changed for {ext}");
            AssertClean(root);
            Store.Export(state,path);
            Assert(!original.SequenceEqual(File.ReadAllBytes(path)),$"Valid export did not replace {ext}");
        }

        using(var json=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"result.json")))){
            Assert(json.RootElement.GetProperty("Roots")[0].GetString()==privateRoot,"JSON lost the library root");
            Assert(json.RootElement.GetProperty("History")[0].GetProperty("Seconds").GetDouble()==42,"JSON lost history");
        }
        var csv=File.ReadAllText(Path.Combine(root,"result.csv"));
        Assert(csv.Contains("\"'@系列\"")&&csv.Contains("\"潮声, \"\"来信\"\"\r\n续\""),"CSV escaping lost export data");
        using(var zip=ZipFile.OpenRead(Path.Combine(root,"result.xlsx"))){
            using var stream=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            XNamespace sheet="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var cells=XDocument.Load(stream).Descendants(sheet+"t").Select(e=>e.Value).ToArray();
            Assert(cells.Contains("私密长评：字面 _x005F_x0041_ 和分页_x000C_回车_x000D_"),"SpreadsheetML escape data differs");
        }
        var markdown=File.ReadAllText(Path.Combine(root,"result.md"));
        Assert(markdown.Contains(opinion)&&markdown.Contains("只供本人编辑"),"Markdown lost review or draft");
        var shared=File.ReadAllLines(Path.Combine(root,"result.txt"));
        Assert(shared.SequenceEqual(new[]{"潮声, \"来信\"  续　第 2 季　(2026)"}),"Shared list exposed data beyond title, season and year");
        Console.WriteLine("PASS five exports replace unlocked targets, preserve locked targets, and keep private fields out of shared text");

        var longName=Path.Combine(root,new string('a',251)+".txt");
        File.WriteAllText(longName,"existing file at the supported component limit");
        Store.Export(state,longName);
        Assert(File.ReadAllLines(longName).SequenceEqual(shared),"Export failed at the filesystem component length limit");
        Console.WriteLine("PASS 255-character existing filename can be replaced");

        var xlsx=Path.Combine(root,"result.xlsx");
        var priorSpreadsheet=File.ReadAllBytes(xlsx);
        season.Review=new string('x',32768);
        ExpectFailure(()=>Store.Export(state,xlsx),e=>e is InvalidDataException);
        Assert(priorSpreadsheet.SequenceEqual(File.ReadAllBytes(xlsx)),"Partial XLSX write replaced the previous export");
        var jsonPath=Path.Combine(root,"result.json");
        var priorJson=File.ReadAllBytes(jsonPath);
        state.History[0].Seconds=double.NaN;
        ExpectFailure(()=>Store.Export(state,jsonPath),e=>e is ArgumentException);
        Assert(priorJson.SequenceEqual(File.ReadAllBytes(jsonPath)),"Failed JSON serialization replaced the previous export");
        AssertClean(root);
        Console.WriteLine("PASS spreadsheet writer and JSON serialization failures preserve old files and remove temporary files");
    }

    static void AssertClean(string folder)=>Assert(!Directory.EnumerateFiles(folder,"*.tmp").Any(),"Temporary export file was left behind");

    static void ExpectFailure(Action action,Func<Exception,bool> expected)
    {
        try{action();}
        catch(Exception error)when(expected(error)){return;}
        throw new InvalidOperationException("Export unexpectedly succeeded");
    }

    static void Assert(bool condition,string message)
    {
        if(!condition)throw new InvalidOperationException(message);
    }
}
