using System.Globalization;
using System.Runtime.InteropServices;

namespace YumeCream.Mini;

// Intentionally separate from the normal player. No generic command interface
// is exposed to input handlers or the IPC boundary.
internal sealed partial class SilentVideo
{
    const string Lib="libmpv-2.dll";
    [DllImport(Lib)] static extern nint mpv_create();
    [DllImport(Lib)] static extern int mpv_initialize(nint handle);
    [DllImport(Lib)] static extern void mpv_terminate_destroy(nint handle);
    [DllImport(Lib)] static extern int mpv_set_option_string(nint handle,string name,string value);
    [DllImport(Lib)] static extern nint mpv_get_property_string(nint handle,string name);
    [DllImport(Lib)] static extern int mpv_set_property_string(nint handle,string name,string value);
    [DllImport(Lib)] static extern void mpv_free(nint value);
    [DllImport(Lib)] static extern nint mpv_wait_event(nint handle,double timeout);
    [DllImport(Lib)] static extern int mpv_command_ret(nint handle,[In] nint[] args,out Node result);
    [DllImport(Lib)] static extern void mpv_free_node_contents(ref Node result);
    [DllImport(Lib)] static extern int mpv_command_async(nint handle,ulong token,[In] nint[] args);
    [StructLayout(LayoutKind.Sequential)]
    struct Node { internal long Value; internal int Format; }
    [StructLayout(LayoutKind.Sequential)]
    struct Map { internal int Count; internal nint Values,Keys; }
    [StructLayout(LayoutKind.Sequential)]
    struct RawEvent { internal Event Id; internal int Error; internal ulong Token; internal nint Data; }
    enum Event { None=0, Shutdown=1, Reply=5, StartFile=6, EndFile=7, FileLoaded=8, Restart=21, Overflow=24 }

    nint _handle;
    static string F(double value)=>value.ToString("0.######",CultureInfo.InvariantCulture);

    internal SilentVideo(nint hwnd,bool software)
    {
        if(hwnd==0 || (_handle=mpv_create())==0) throw new InvalidOperationException("无法创建小窗播放器。");
        _software=software;
        try
        {
            void Option(string name,string value)
            {
                if(mpv_set_option_string(_handle,name,value)<0)
                    throw new InvalidOperationException("小窗播放组件不兼容。");
            }
            // No trailing comma: mpv must never try another output driver, even
            // on initialization failure. These options precede mpv_initialize.
            Option("config","no");
            Option("ao","null");
            Option("aid","no");
            Option("mute","yes");
            Option("volume","0");
            Option("pause","yes");
            foreach(var key in new[]{"input-vo-keyboard","input-default-bindings","input-terminal","terminal",
                "input-builtin-bindings","input-builtin-drag-and-drop","input-media-keys","input-cursor",
                "input-builtin-dragging","window-dragging",
                "audio-file-auto","sub-auto","ordered-chapters","access-references","autoload-files",
                "load-unsafe-playlists","gpu-shader-cache","resume-playback","save-position-on-quit"})
                Option(key,"no");
            // The locked build omits scripting. If present, it must be disabled.
            foreach(var key in new[]{"osc","load-scripts","ytdl"})
            {
                var status=mpv_set_option_string(_handle,key,"no");
                if(status<0 && status!=-5)throw new InvalidOperationException("无法禁用播放器脚本。");
            }
            Option("keep-open","yes");
            Option("osd-level","0");
            Option("wid",hwnd.ToString(CultureInfo.InvariantCulture));
            Option("vo","gpu-next");
            Option("gpu-api","d3d11");
            Option("gpu-context","d3d11");
            Option("hwdec",software?"no":"auto");
            if(mpv_initialize(_handle)<0)throw new InvalidOperationException("无法初始化小窗播放器。");
            VerifySilence();
        }
        catch { Dispose(); throw; }
    }

    string Read(string key)
    {
        if(_handle==0) throw new InvalidOperationException("小窗已停止。");
        var data=mpv_get_property_string(_handle,key);
        if(data==0)return "";
        try { return Marshal.PtrToStringUTF8(data)??""; }
        finally {mpv_free(data);}
    }
    double Number(string key,double fallback=0)=>
        double.TryParse(Read(key),NumberStyles.Float,CultureInfo.InvariantCulture,out double value)
            && double.IsFinite(value)?value:fallback;
    internal string OutputName=>Read("current-ao");
    void VerifySilence()
    {
        if(Read("options/ao")=="null" && Read("options/aid")=="no" && Read("mute")=="yes" &&
            Number("volume",-1)==0 && OutputName=="" && Read("audio-codec-name")=="")return;
        Dispose();
        throw new InvalidOperationException("静音保护未通过，小窗已停止。");
    }

    void Set(string key,string value)
    {
        // Restrict runtime mutations here as well as at the IPC boundary.
        // In particular neither ao nor audio-device may change after init.
        if(key is not ("pause" or "speed" or "hwdec" or "sid" or "sub-delay" or
            "sub-visibility" or "sub-scale" or "sub-pos" or "sub-codepage") ||
            key=="sub-codepage" && value is not ("auto" or "gb18030" or "big5" or "cp932"))
            throw new InvalidOperationException("小窗不支持这项播放设置。");
        if(_handle==0 || mpv_set_property_string(_handle,key,value)<0)
            throw new InvalidOperationException("无法应用小窗播放设置。");
    }
    // argv preserves literal filenames. Only local load, seek and subtitle
    // requests are issued. libmpv does not retain these buffers on return.
    long Send(params string[] command)
    {
        if(_handle==0 || command[0] is not ("loadfile" or "seek" or "sub-add"))
            throw new InvalidOperationException("小窗不支持这项操作。");
        var argv=new nint[command.Length+1];
        try
        {
            for(int i=0;i<command.Length;i++)argv[i]=Marshal.StringToCoTaskMemUTF8(command[i]);
            if(command[0]=="sub-add")
                return mpv_command_async(_handle,_generation,argv)>=0?1:0;
            int status=mpv_command_ret(_handle,argv,out var result);
            if(status<0)throw new InvalidOperationException("无法加载或定位视频。");
            try
            {
                if(command[0]!="loadfile")return 0;
                if(result.Format==8 /* node map */ && result.Value!=0)
                {
                    var map=Marshal.PtrToStructure<Map>((nint)result.Value);
                    for(int i=0;i<map.Count;i++)
                    {
                        var key=Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(map.Keys,i*nint.Size));
                        if(key!="playlist_entry_id")continue;
                        var id=Marshal.PtrToStructure<Node>(map.Values+i*Marshal.SizeOf<Node>());
                        if(id.Format==4 /* int64 */ && id.Value>0)return id.Value;
                    }
                }
                throw new InvalidOperationException("无法识别小窗加载任务。");
            }
            finally {mpv_free_node_contents(ref result);}
        }
        finally {foreach(var p in argv)if(p!=0)Marshal.FreeCoTaskMem(p);}
    }
    public void Dispose()
    {
        Ready=Playing=false;
        var handle=Interlocked.Exchange(ref _handle,0);
        if(handle!=0)mpv_terminate_destroy(handle);
    }
}
