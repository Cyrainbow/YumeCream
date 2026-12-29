using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

namespace AnimeDesk;

public sealed partial class Store
{
    static readonly Regex ExcelTextEscapes=new(@"_(?=x[0-9A-Fa-f]{4}_)|[\x00-\x08\x0B-\x0D\x0E-\x1F\uFFFE\uFFFF]|"+
        @"[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]",RegexOptions.CultureInvariant);

    public static void Export(LibraryState state,string path)
    {
        var destination=Path.GetFullPath(path);
        var ext=Path.GetExtension(destination).ToLowerInvariant();
        if(ext is not (".json" or ".csv" or ".xlsx" or ".md" or ".txt"))throw new ArgumentException("不支持此导出格式。");
        var tmp=Path.Combine(Path.GetDirectoryName(destination)!,".export-"+Guid.NewGuid().ToString("N")+".tmp");
        bool temporaryCreated=false;
        try{
            using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                temporaryCreated=true;
                switch(ext){
                    case ".json":
                        JsonSerializer.Serialize(stream,new {FormatVersion=Version,ExportedUtc=DateTime.UtcNow,
                            state.Seasons,state.History,state.Captures,state.Roots,state.FolderRules,state.IgnoredPaths},
                            new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
                        break;
                    case ".xlsx": Spreadsheet(state,stream);break;
                    default:
                        using(var writer=new StreamWriter(stream,new UTF8Encoding(ext==".csv"),leaveOpen:true)){
                            if(ext==".csv"){
                                foreach(var row in Table(state))writer.WriteLine(string.Join(",",row.Select(Quote)));
                            }else if(ext==".md"){
                                writer.WriteLine("# 我的番剧长评\n");
                                foreach(var s in state.Seasons){
                                    writer.WriteLine($"## {OneLine(s.Name)} · 第 {s.Number} 季\n");
                                    if(s.Rating>0)writer.WriteLine($"个人评分 {s.Rating}/10\n");
                                    writer.WriteLine(s.Review+"\n");
                                    if(s.Draft!=""&&s.Draft!=s.Review)writer.WriteLine("### 草稿\n\n"+s.Draft+"\n");
                                }
                            }else{
                                // Shared text never includes private notes, ratings,
                                // tags, locations or watched state.
                                foreach(var s in state.Seasons)writer.WriteLine($"{OneLine(s.Name)}　第 {s.Number} 季"+(s.Year>0?$"　({s.Year})":""));
                            }
                        }
                        break;
                }
                stream.Flush(flushToDisk:true);
            }
            File.Move(tmp,destination,true);
            temporaryCreated=false;
        }finally{
            if(temporaryCreated){
                try{File.Delete(tmp);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
    static string OneLine(string s)=>s.Replace('\r',' ').Replace('\n',' ');
    static string Quote(string value)
    {
        if(value.TrimStart() is ['=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠', ..] || value.StartsWith('\t')||value.StartsWith('\r')||value.StartsWith('\n'))
            value="'"+value;
        return "\""+value.Replace("\"","\"\"")+"\"";
    }
    static IEnumerable<string[]> Table(LibraryState state)
    {
        yield return ["系列","季度名称","季","年份","总集数","已看正片","状态","收藏","个人评分","Bangumi 评分","标签","收藏夹","评价"];
        var culture=CultureInfo.InvariantCulture;
        foreach(var s in state.Seasons){
            yield return [s.Series,s.Name,s.Number.ToString(culture),s.Year>0?s.Year.ToString(culture):"",s.Total>0?s.Total.ToString(culture):"",
                s.Episodes.Count(e=>e.Kind=="正片"&&e.Watched).ToString(culture),s.Status,s.Favorite?"是":"否",
                s.Rating>0?s.Rating.ToString(culture):"",s.Score>0?s.Score.ToString("0.0",culture):"",
                string.Join("、",s.Tags),string.Join("、",s.Collections),s.Review];
        }
    }
    static void Spreadsheet(LibraryState state,Stream output)
    {
        using var zip=new ZipArchive(output,ZipArchiveMode.Create,true);
        void Write(string name,string value){using var writer=new StreamWriter(zip.CreateEntry(name).Open());writer.Write(value);}
        Write("[Content_Types].xml","""
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
            <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
            <Default Extension="xml" ContentType="application/xml"/>
            <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
            <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);
        Write("_rels/.rels","""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>
            """);
        Write("xl/workbook.xml","""
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="番剧档案" sheetId="1" r:id="rId1"/></sheets></workbook>
            """);
        Write("xl/_rels/workbook.xml.rels","""
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>
            """);
        const string ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var part=zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
        using var xml=XmlWriter.Create(part,new XmlWriterSettings {Encoding=new UTF8Encoding(false)});
        xml.WriteStartElement("worksheet",ns);
        xml.WriteRaw("""<sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" state="frozen"/></sheetView></sheetViews><cols><col min="1" max="2" width="32" customWidth="1"/><col min="3" max="10" width="16" customWidth="1"/><col min="11" max="12" width="30" customWidth="1"/><col min="13" max="13" width="60" customWidth="1"/></cols>""");
        xml.WriteStartElement("sheetData",ns);
        int r=0;
        foreach(var row in Table(state)){
            ++r;xml.WriteStartElement("row",ns);xml.WriteAttributeString("r",r.ToString());
            for(int i=0;i<row.Length;i++){
                var text=row[i];
                if(text.Length>32767)throw new InvalidDataException("有长评超出 Excel 单元格长度，请改为 CSV、Markdown 或 JSON。");
                xml.WriteStartElement("c",ns);xml.WriteAttributeString("r",$"{(char)('A'+i)}{r}");
                xml.WriteAttributeString("t","inlineStr");
                xml.WriteStartElement("is",ns);xml.WriteStartElement("t",ns);
                xml.WriteAttributeString("xml","space","http://www.w3.org/XML/1998/namespace","preserve");
                // SpreadsheetML escapes XML control characters and reserves the same
                // escape syntax in literal cell text.
                xml.WriteString(ExcelTextEscapes.Replace(text,match=>$"_x{(int)match.Value[0]:X4}_"));
                xml.WriteEndElement();xml.WriteEndElement();xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.WriteStartElement("autoFilter",ns);xml.WriteAttributeString("ref",$"A1:M{r}");xml.WriteEndElement();
        xml.WriteEndElement();
    }
}
