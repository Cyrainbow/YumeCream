using System.Buffers;
using System.IO;

namespace AnimeDesk;

// One normalized folder has either one unambiguous meaning or a conflict.
// Preserve old records verbatim until an explicit move, correction or reset.
internal sealed class FolderBindings
{
    static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;
    internal static IEqualityComparer<string> Comparer {get;}=new PathComparer();
    sealed class PathComparer:IEqualityComparer<string>
    {
        public bool Equals(string? x,string? y)=>ReferenceEquals(x,y)||
            x!=null&&y!=null&&Paths.Equals(Key(x),Key(y));
        public int GetHashCode(string value)=>Paths.GetHashCode(Key(value));
    }
    readonly Dictionary<string,FolderBinding?> rules=new(Paths);

    internal FolderBindings(IEnumerable<FolderBinding> bindings,IReadOnlySet<string>? reviewIds=null)
    {
        foreach(var rule in bindings){
            var folder=Key(rule.Folder);
            // An old binding to a review owner must not authorize any offset,
            // fingerprint move or automatic folder match, even on its own.
            if(reviewIds?.Contains(rule.SeasonId)==true){rules[folder]=null;continue;}
            if(rules.TryGetValue(folder,out var previous)){
                if(previous!=null&&!Equivalent(previous,rule))rules[folder]=null;
            }else rules.Add(folder,rule);
        }
    }

    internal static string Canonical(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    enum Form { Unsupported, Ordinary, Drive, Share, Literal }
    static readonly SearchValues<char> Invalid=SearchValues.Create(Path.GetInvalidFileNameChars());
    internal static bool CanUse(string? path)=>Classify(path.AsSpan(),out _)!=Form.Unsupported;

    // These keys never access the filesystem or resolve a short name, mount
    // or reparse point. IO continues to use the original, possibly extended,
    // spelling. Unsupported legacy records remain opaque to normal paths.
    internal static string Key(string path)
    {
        if(string.IsNullOrEmpty(path))return "";
        var form=Classify(path,out bool collapse);
        if(form==Form.Unsupported)return path;
        var key=form switch{
            Form.Drive=>path[4..],
            Form.Share=>@"\\"+path[8..],
            _=>path.Replace('/','\\')
        };
        return collapse?Collapse(key):Path.TrimEndingDirectorySeparator(key);
    }

    static string Collapse(string key,bool trimOrdinary=false)
    {
        var root=Path.GetPathRoot(key)!;
        var parts=new List<string>();
        foreach(string part in key[root.Length..].Split('\\',StringSplitOptions.RemoveEmptyEntries)){
            if(part==".")continue;
            if(part==".."){if(parts.Count>0)parts.RemoveAt(parts.Count-1);}
            else parts.Add(trimOrdinary?part.TrimEnd(' ','.'):part);
        }
        return parts.Count==0?Path.TrimEndingDirectorySeparator(root):Path.Join(root,string.Join('\\',parts));
    }

    // A literal extended component has a distinct key even if its *parent*
    // has an ordinary spelling. Detect migration hazards only. Never open or
    // store these projections, or silently leave a child behind on a move.
    internal static bool UnsafeUnder(string path,string root)
    {
        if(string.IsNullOrEmpty(path)||string.IsNullOrEmpty(root))return false;
        var form=Classify(path,out _);
        if(form is not (Form.Literal or Form.Unsupported))return false;
        static string Projection(string value)
        {
            value=value.Replace('/','\\');
            const StringComparison mode=StringComparison.Ordinal;
            if(!value.StartsWith(@"\\?\",mode)&&!value.StartsWith(@"\\.\",mode)&&!value.StartsWith(@"\??\",mode))return value;
            return value.AsSpan(4).StartsWith(@"UNC\",StringComparison.OrdinalIgnoreCase)
                ?@"\\"+value[8..]:value[4..];
        }
        var candidate=Projection(path);
        if(!Path.IsPathFullyQualified(candidate))return false;
        var parent=Projection(Key(root));
        bool Within(string p)=>p.StartsWith(parent,StringComparison.OrdinalIgnoreCase)&&
            (p.Length==parent.Length||parent.EndsWith('\\')||p[parent.Length]=='\\');
        return Within(candidate)||form==Form.Unsupported&&Within(Collapse(candidate,true));
    }

    static Form Classify(ReadOnlySpan<char> path,out bool collapse)
    {
        collapse=false;
        bool extended=path.StartsWith(@"\\?\");
        if(extended&&path.Contains('/'))return Form.Unsupported;
        bool share=extended?path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase):
            path.Length>=2&&Separator(path[0])&&Separator(path[1]);
        var body=path[(extended?4:0)..];
        if(!share&&(body.Length<3||!char.IsAsciiLetter(body[0])||body[1]!=':'||!Separator(body[2])))
            return Form.Unsupported;
        body=body[(share?(extended?4:2):3)..];
        int required=share?2:0;
        var form=!extended?Form.Ordinary:share?Form.Share:Form.Drive;
        while(!body.IsEmpty){
            int split=body.IndexOfAny('\\','/');
            var part=split<0?body:body[..split];
            body=split<0?default:body[(split+1)..];
            if(part.IsEmpty||part is "." or ".."){
                if(extended||required>0)return Form.Unsupported;
                collapse=true;
                continue;
            }
            if(part.IndexOfAny(Invalid)>=0||Device(part))return Form.Unsupported;
            if(required==1&&(part.Equals("pipe",StringComparison.OrdinalIgnoreCase)||
                part.Equals("mailslot",StringComparison.OrdinalIgnoreCase)||
                part.Equals("IPC$",StringComparison.OrdinalIgnoreCase)))return Form.Unsupported;
            if(part[^1] is '.' or ' '){
                // An extended path may name a literal "folder." or "folder ".
                // Folding that prefix would silently point at a different file.
                if(!extended||required>0||part.Trim(". ").IsEmpty)return Form.Unsupported;
                form=Form.Literal;
            }
            if(required>0)required--;
        }
        return required==0?form:Form.Unsupported;
    }

    static bool Separator(char c)=>c is '\\' or '/';
    static bool Device(ReadOnlySpan<char> part)
    {
        int dot=part.IndexOf('.');
        var stem=(dot<0?part:part[..dot]).TrimEnd(' ');
        const StringComparison mode=StringComparison.OrdinalIgnoreCase;
        return stem.Equals("CON",mode)||stem.Equals("NUL",mode)||stem.Equals("AUX",mode)||stem.Equals("PRN",mode)||
            stem.Equals("CONIN$",mode)||stem.Equals("CONOUT$",mode)||
            stem.Length==4&&"0123456789¹²³".Contains(stem[3])&&
                (stem[..3].Equals("COM",mode)||stem[..3].Equals("LPT",mode));
    }

    static bool Equivalent(FolderBinding left,FolderBinding right)=>
        left.SeasonId==right.SeasonId&&left.Offset==right.Offset&&left.FileSeason==right.FileSeason;

    internal HashSet<string> BoundFolders()=>rules.Where(kv=>kv.Value!=null).Select(kv=>kv.Key).ToHashSet(Comparer);

    internal static bool MatchesSource(SeasonSource source,ParsedName name)=>
        source.Number==name.Season&&source.Series!=null&&string.Equals(MediaNames.NormalizeText(source.Series).Trim(),
            MediaNames.NormalizeText(name.Title).Trim(),StringComparison.OrdinalIgnoreCase);

    internal (FolderBinding? Rule,bool Conflict) For(string folder)=>
        rules.Count>0&&rules.TryGetValue(Key(folder),out var rule)?(rule,rule==null):(null,false);

    internal static List<FolderBinding> Project(IEnumerable<FolderBinding> source,
        Func<string,string> remap,Func<string,bool> inDestination)
    {
        var result=new List<FolderBinding>();
        var affected=new Dictionary<string,FolderBinding>(Paths);
        foreach(var rule in source){
            var folder=remap(rule.Folder);
            if(!inDestination(folder)){result.Add(rule);continue;}
            string key=Key(folder);
            if(affected.TryGetValue(key,out var other)){
                if(Equivalent(other,rule))continue;
                throw new InvalidOperationException("目标文件夹或子目录的识别规则冲突，指定的季度或集数偏移不同。"+
                    "请先在「设置 → 媒体库」忘记冲突的规则，再重新迁移。\n"+folder);
            }
            var mapped=rule with{Folder=folder};
            affected.Add(key,mapped);
            result.Add(mapped);
        }
        return result;
    }
}
