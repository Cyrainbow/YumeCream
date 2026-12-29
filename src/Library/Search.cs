using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace AnimeDesk;

internal static class SearchIndex
{
    // Windows ships ICU transliterators. Keep aliases searchable when the optional
    // transliterator is unavailable on a stripped-down system.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern IntPtr utrans_openU(string id, int length, int direction, IntPtr rules, int rlen, IntPtr error, ref int code);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern void utrans_transUChars(IntPtr t,[In,Out] char[] value,ref int length,int capacity,int start,ref int limit,ref int code);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", ExactSpelling=true)]
    static extern void utrans_close(IntPtr t);
    static readonly object Sync=new();
    const int MaxKeys=65536;
    static readonly Dictionary<string,LinkedListNode<(string Key,string[] Value)>> Keys=new(StringComparer.Ordinal);
    static readonly LinkedList<(string Key,string[] Value)> Order=new();
    static readonly Regex WordRegex=new(@"[\p{L}\p{Nd}]+",RegexOptions.Compiled|RegexOptions.CultureInvariant);
    static bool unavailable;
    static IntPtr handle;
    static SearchIndex() => AppDomain.CurrentDomain.ProcessExit+=(_,_) => {
        lock(Sync) if(handle!=IntPtr.Zero){utrans_close(handle);handle=IntPtr.Zero;}
    };
    public static string Fold(string value)
    {
        var sb=new StringBuilder(value.Length);
        foreach(var c in MediaNames.NormalizeText(value,NormalizationForm.FormKC))
            if(char.IsLetterOrDigit(c))sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }
    static string[] GetKeys(string original,bool latin)
    {
        lock(Sync){
            if(Keys.TryGetValue(original,out var node)){
                Order.Remove(node);Order.AddFirst(node);
                var existing=node.Value.Value;
                if(!latin||existing.Length>1)return existing;
            }
            var normalized=node?.Value.Value[0]??Fold(original);
            // A search in the original script does not need the ICU pinyin
            // transform. Upgrade a cached title only on a Latin query.
            if(!latin)return Cache([normalized]);
            var result=new List<string>{normalized};
            if(!unavailable && original.Any(c=>c>='\u3400'&&c<='\u9fff') && original.Length<=1024){
                int code=0;
                try {
                    if(handle==IntPtr.Zero) handle=utrans_openU("Han-Latin; Latin-ASCII",-1,0,IntPtr.Zero,0,IntPtr.Zero,ref code);
                    if(handle==IntPtr.Zero)unavailable=true;
                    else {
                        var chars=new char[original.Length*12+16];
                        original.CopyTo(0,chars,0,original.Length);
                        int len=original.Length,limit=len;
                        utrans_transUChars(handle,chars,ref len,chars.Length,0,ref limit,ref code);
                        if(code<=0 && len>=0 && len<chars.Length){
                            var py=new string(chars,0,len);
                            result.Add(Fold(py));
                            result.Add(Fold(string.Concat(WordRegex.Matches(py).Select(m=>m.Value[0]))));
                        }
                    }
                }
                catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException){unavailable=true;}
            }
            if(result.Count==1)result.Add("");
            return Cache(result.ToArray());

            string[] Cache(string[] value)
            {
                if(node!=null)node.Value=(original,value);
                else{
                    if(Keys.Count>=MaxKeys){
                        Keys.Remove(Order.Last!.Value.Key);
                        Order.RemoveLast();
                    }
                    Keys[original]=Order.AddFirst((original,value));
                }
                return value;
            }
        }
    }
    internal static void Prepare(string value)
    {
        try{GetKeys(value,true);}catch(ArgumentException){ /* malformed title, no phonetic index */ }
    }
    public static bool Contains(string? value,string folded)
    {
        if(string.IsNullOrWhiteSpace(value))return false;
        var keys=GetKeys(value,folded.AsSpan().IndexOfAnyInRange('a','z')>=0);
        foreach(var key in keys){
            if(key.Length==0)continue;
            if(key.Contains(folded,StringComparison.Ordinal))return true;
            // One wrong character, missing character or extra character in a title.
            if(folded.Length>=4 && Math.Abs(folded.Length-key.Length)<=1 && Near(key,folded))return true;
        }
        return false;
    }
    static bool Near(string a,string b)
    {
        if(a.Length>b.Length)(a,b)=(b,a);
        bool changed=false;
        for(int i=0,j=0;i<a.Length;i++,j++){
            if(a[i]==b[j])continue;
            if(changed)return false;
            changed=true;
            if(a.Length!=b.Length)i--;
        }
        return true;
    }
}
