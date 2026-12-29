using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AnimeDesk;

// Use the same token vocabulary for discovery, track labels and preference
// ranking. In particular, scjp, sc+jp and jp_sc describe the same track.
internal static class SubtitleLanguage
{
    [Flags]
    enum Lang { None=0, Simplified=1, Traditional=2, Chinese=4, Japanese=8, English=16, Cantonese=32, Korean=64 }
    static readonly Dictionary<string,Lang> Tags=BuildTags();
    static readonly char[] Delimiters=" ._[]()-+&/\\,，、{}【】「」『』|~·\t".ToCharArray();
    internal const int Other=10;
    const int SampleSize=65536;

    internal static string DetectCodepage(string path)
    {
        try
        {
            using var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var buffer=new byte[SampleSize];
            int count=file.ReadAtLeast(buffer,SampleSize,throwOnEndOfStream:false);
            return DetectCodepage(buffer.AsSpan(0,count),path);
        }
        catch(IOException){return "";}
        catch(UnauthorizedAccessException){return "";}
    }

    internal static string DetectCodepage(ReadOnlySpan<byte> data,string path="")
    {
        if(data is [0xef,0xbb,0xbf,..] or [0xff,0xfe,..] or [0xfe,0xff,..] or [0,0,0xfe,0xff,..])return "";
        if(data.Length>SampleSize)data=data[..SampleSize];
        var utf8=data;
        if(data.Length==SampleSize){
            // Only discard a possible partial scalar, never an invalid sequence.
            for(int n=1;n<=3;n++)
                if(Rune.DecodeFromUtf8(data[^n..],out _,out _)==System.Buffers.OperationStatus.NeedMoreData){
                    utf8=data[..^n];
                    break;
                }
        }
        if(System.Text.Unicode.Utf8.IsValid(utf8))return "";

        var hints=Lang.None;
        foreach(var token in Tokens(Normalize(Path.GetFileNameWithoutExtension(path))))
            hints|=Tag(token);
        string best="gb18030";
        int errors=int.MaxValue,score=0;
        foreach(var language in new[]{Lang.Simplified,Lang.Traditional,Lang.Japanese}){
            var (invalid,points)=Score(data,language);
            if(invalid==0 && (hints&language)!=0)points+=12;
            if(invalid>errors || invalid==errors && points<=score)continue;
            errors=invalid;
            score=points;
            best=language switch{Lang.Traditional=>"big5",Lang.Japanese=>"cp932",_=>"gb18030"};
        }
        return best;
    }

    static (int Invalid,int Points) Score(ReadOnlySpan<byte> data,Lang language)
    {
        int invalid=0,points=0;
        for(int i=0;i<data.Length;i++){
            byte lead=data[i];
            if(lead<0x80)continue;
            if(language==Lang.Japanese && lead is >=0xa1 and <=0xdf){points++;continue;}
            if(lead is <0x81 or >0xfe || i+1==data.Length){invalid++;continue;}
            byte trail=data[i+1];
            bool low=trail is >=0x40 and <=0x7e;
            if(language==Lang.Simplified){
                if(trail is >=0x30 and <=0x39 && i+3<data.Length &&
                    data[i+2] is >=0x81 and <=0xfe && data[i+3] is >=0x30 and <=0x39){
                    points+=10;
                    i+=3;
                    continue;
                }
                if(!low && trail is not (>=0x80 and <=0xfe)){invalid++;continue;}
                points+=lead is >=0xa1 and <=0xf7 && trail>=0xa1?6:2;
            }
            else if(language==Lang.Traditional){
                if(!low && trail is not (>=0xa1 and <=0xfe)){invalid++;continue;}
                // High trails overlap GB2312. Low trails are stronger Big5 evidence.
                points+=lead is >=0xa1 and <=0xc6?(low?8:6):2;
            }
            else{
                if(lead is not (<=0x9f or >=0xe0 and <=0xfc) ||
                    !low && trail is not (>=0x80 and <=0xfc)){invalid++;continue;}
                bool kana=lead==0x82 && trail is >=0x9f and <=0xf1 || lead==0x83 && trail<=0x96;
                points+=kana?10:3;
            }
            i++;
        }
        return (invalid,points);
    }

    static Dictionary<string,Lang> BuildTags()
    {
        var tags=new Dictionary<string,Lang>(StringComparer.Ordinal);
        string[] sc=["sc","chs","hans","gb","gbk","gb2312","gb18030","cn","zhcn","zhsg","zhhans","zhchs","zhs"];
        string[] tc=["tc","cht","hant","big5","tw","hk","zhtw","zhhk","zhhant","zhcht","zht"];
        string[] zh=["zh","chi","zho","cmn","chinese"];
        string[] jp=["jp","ja","jpn","jap","japanese","sjis","shiftjis","cp932"];
        string[] en=["en","eng","english"];
        void Add(Lang language,params string[] names)
        {
            foreach(var name in names)tags[name]=language;
        }
        Add(Lang.Simplified,sc); Add(Lang.Traditional,tc); Add(Lang.Chinese,zh);
        Add(Lang.Japanese,jp); Add(Lang.English,en);
        Add(Lang.Simplified,"简","簡","简体","簡體","简中","簡中","简体中文","簡體中文","中文简体","中文簡體","simplified");
        Add(Lang.Traditional,"繁","繁体","繁體","繁中","繁体中文","繁體中文","中文繁体","中文繁體","traditional");
        Add(Lang.Chinese,"中文","国语","國語","汉语","漢語");
        Add(Lang.Japanese,"日","日文","日语","日語","日本語","日本语");
        Add(Lang.English,"英","英文","英语","英語");
        Add(Lang.Korean,"ko","kor","韩语","韩文");
        Add(Lang.Cantonese,"yue","粤语","粵語");
        foreach(var (chinese,aliases) in new[]{(Lang.Simplified,sc),(Lang.Traditional,tc),(Lang.Chinese,zh)})
            foreach(var alias in aliases)
                foreach(var (second,tokens) in new[]{(Lang.Japanese,jp),(Lang.English,en)})
                    foreach(var token in tokens)Add(chinese|second,alias+token,token+alias);
        Add(Lang.Simplified|Lang.Japanese,"简日","簡日","日简","日簡","简中日","簡中日","简体日文","簡體日文","简体中日","簡體中日","chsj","jchs");
        Add(Lang.Traditional|Lang.Japanese,"繁日","日繁","繁中日","繁体日文","繁體日文","繁体中日","繁體中日","chtj","jcht");
        Add(Lang.Chinese|Lang.Japanese,"中日","日中");
        Add(Lang.Simplified|Lang.English,"简英","簡英","英简","英簡","简中英","簡中英");
        Add(Lang.Traditional|Lang.English,"繁英","英繁","繁中英");
        Add(Lang.Chinese|Lang.English,"中英","英中");
        return tags;
    }

    internal static string Normalize(string s)=>s.Normalize(NormalizationForm.FormKC).ToLowerInvariant()
        .Replace('【','[').Replace('】',']').Replace('「','[').Replace('」',']').Replace('–','-').Replace('—','-');
    internal static string[] Tokens(string normalized)=>normalized.Split(Delimiters,StringSplitOptions.RemoveEmptyEntries);
    static Lang Tag(string token)
    {
        if(Tags.TryGetValue(token,out var tag))return tag;
        token=token.Replace("字幕","").Replace("双语","").Replace("雙語","").Replace("特效","");
        return Tags.GetValueOrDefault(token);
    }
    internal static bool IsTag(string token)=>Tag(token)!=Lang.None;
    internal static bool IsLanguageFolder(string name)
    {
        var tokens=Tokens(Normalize(name));
        return tokens.Any(IsTag) && tokens.All(t=>IsTag(t)||t is "双语" or "雙語" or "字幕");
    }
    internal static bool IsPartial(string text)=>Regex.IsMatch(text,
        @"(?:^|[^a-z0-9])(?:forced|signs|songs|commentary)(?:$|[^a-z0-9])|仅标识|仅特效|强制字幕",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    static Lang Read(string text)
    {
        var value=Lang.None;
        foreach(var token in Tokens(Normalize(text)))value|=Tag(token);
        // Embedded tracks sometimes have prose labels such as 日语原声.
        if(value==Lang.None){
            if(Regex.IsMatch(text,"简体|簡體|简中|簡中"))return Lang.Simplified;
            if(Regex.IsMatch(text,"繁体|繁體|繁中"))return Lang.Traditional;
            if(Regex.IsMatch(text,"中文|国语|國語|汉语|漢語"))return Lang.Chinese;
            if(Regex.IsMatch(text,"日文|日语|日語|日本語"))return Lang.Japanese;
            if(Regex.IsMatch(text,"英文|英语|英語"))return Lang.English;
        }
        return value;
    }
    static string Label(Lang lang)
    {
        bool Has(Lang value)=>(lang&value)!=0;
        if(Has(Lang.Simplified))return Has(Lang.Japanese)?"简日双语":Has(Lang.English)?"简英双语":"简体中文";
        if(Has(Lang.Traditional))return Has(Lang.Japanese)?"繁日双语":Has(Lang.English)?"繁英双语":"繁体中文";
        if(Has(Lang.Chinese))return Has(Lang.Japanese)?"中日双语":Has(Lang.English)?"中英双语":"中文";
        if(Has(Lang.Japanese))return "日语";
        if(Has(Lang.English))return "英语";
        if(Has(Lang.Cantonese))return "粤语";
        if(Has(Lang.Korean))return "韩语";
        return "";
    }
    internal static int Rank(string label)=>label switch{
        "简日双语"=>0,"简体中文"=>1,"简英双语"=>2,"中日双语"=>3,"中文"=>4,"中英双语"=>5,
        "繁日双语"=>6,"繁体中文"=>7,"繁英双语"=>8,_=>Other
    };
    internal static string FileLabel(string file)
    {
        // Ignore release group, title and source-country tags before the episode.
        var lang=Lang.None;
        var tokens=Tokens(Normalize(Path.GetFileNameWithoutExtension(file)));
        for(int i=tokens.Length-1;i>=0;i--){
            var tag=Tag(tokens[i]);
            if(tag!=Lang.None)lang|=tag;
            else if(tokens[i] is not ("ass" or "ssa" or "srt" or "forced" or "default" or "signs" or "sdh" or "双语" or "雙語" or "字幕"))break;
        }
        if(lang==Lang.None && Path.GetFileName(Path.GetDirectoryName(file)) is {Length:>0} folder &&
            IsLanguageFolder(folder))lang=Read(folder);
        return Label(lang);
    }
    internal static string ForTrack(string language,string title,string file)
    {
        if(file.Length>0 && FileLabel(file) is {Length:>0} label)return label;
        return Label(Read(language)|Read(title));
    }
}
