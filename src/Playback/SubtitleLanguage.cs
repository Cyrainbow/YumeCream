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

    static Dictionary<string,Lang> BuildTags()
    {
        var tags=new Dictionary<string,Lang>(StringComparer.Ordinal);
        string[] sc=["sc","chs","hans","gb","gbk","gb2312","gb18030","cn","zhcn","zhsg","zhhans","zhchs","zhs"];
        string[] tc=["tc","cht","hant","big5","tw","hk","zhtw","zhhk","zhhant","zhcht","zht"];
        string[] zh=["zh","chi","zho","cmn","chinese"];
        string[] jp=["jp","ja","jpn","jap","japanese"];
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
