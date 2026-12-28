using System.IO;
using System.Text.Json;
using YumeCream.Mini;

namespace AnimeDesk;

// Host-only paths. No profile location or preferences file is sent to the child.
internal sealed class MiniPreferences(string root)
{
    internal string GuardFile {get;}=Path.Combine(root,"suspend-autoplay.flag");
    readonly string file=Path.Combine(root,"mini.json");

    internal MiniSettings Read()
    {
        MiniSettings options;
        try{options=JsonSerializer.Deserialize<MiniSettings>(File.ReadAllText(file))??new();}
        catch(Exception ex) when(ex is JsonException or IOException or UnauthorizedAccessException){options=new();}
        options.Normalize();
        options.Pass=false;
        return options;
    }

    internal void Write(MiniSettings options)
    {
        options.Normalize();
        var temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(temp,JsonSerializer.Serialize(options));
            File.Move(temp,file,true);
        }finally{
            try{File.Delete(temp);}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        }
    }

    internal bool BlockAutoplay()
    {
        try{
            if(!File.Exists(GuardFile)){
                using var stream=new FileStream(GuardFile,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                stream.WriteByte(1);
                stream.Flush(true);
            }
            return true;
        }catch(Exception){return false;}
    }

    internal void ClearGuard()
    {
        try{File.Delete(GuardFile);}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }
}
