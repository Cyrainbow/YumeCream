using System.IO;

namespace AnimeDesk;

internal enum CaptureMode { Clean, Subtitles, Both }

// Start on the decoder owner thread. Publish only after encoding has finished.
internal delegate Task<(double Position,bool Clean,bool Subtitles)> CaptureWriter(
    CaptureMode mode,string plain,string captioned);

// Only the frame source can vouch for a completed first PNG. A non-empty
// staging file by itself is not proof that encoding finished.
internal sealed class CaptionWriteFailed(double position,Exception inner)
    : IOException("未能写入带字幕的截图。",inner)
{
    internal double Position { get; }=position;
}

internal readonly record struct CaptureBatch(IReadOnlyList<PlayerCapture> Saved,bool Captioned,bool Incomplete);

internal static class CaptureFiles
{
    // An unavailable destination disables saving/opening, never playback.
    // Check at the point of use: the season or title folder can have been
    // replaced by a junction since the host created the playback request.
    internal static string Folder(string root,PlayerItem item)
    {
        if(!Path.IsPathFullyQualified(root)||root[1]!=':')return "";
        try{
            var folder=Path.Combine(root,Name(item.Title));
            for(DirectoryInfo? current=new(folder);current!=null;current=current.Parent){
                if(current.LinkTarget!=null)return "";
            }
            return folder;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){return "";}
    }

    static string Name(string name)
    {
        var bad=Path.GetInvalidFileNameChars();
        var clean=string.Concat(name.Take(60).Select(c=>bad.Contains(c)?' ':c)).Trim(' ','.');
        if(clean.Length>0 && char.IsHighSurrogate(clean[^1]))clean=clean[..^1];
        if(clean.Length==0)return "未命名";
        var stem=clean.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "AUX" or "NUL" or "PRN" or "CONIN$" or "CONOUT$" ||
            (stem.Length==4 && (stem.StartsWith("COM")||stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3]))
            ? "_"+clean : clean;
    }

    internal static async Task<CaptureBatch> WriteAsync(PlayerItem item,string folder,CaptureMode mode,
        CaptureWriter write,Action<string>? copy,CancellationToken cancel,DateTime? timestamp=null)
    {
        cancel.ThrowIfCancellationRequested();
        if(folder=="")throw new IOException("截图目录不可用。");
        Directory.CreateDirectory(folder);
        string temp=Path.Combine(folder,".capture-"+Guid.NewGuid().ToString("N"));
        string plain=temp+"-0.png", captioned=temp+"-1.png";
        try {
            bool incomplete=false;
            (double Position,bool Clean,bool Subtitles) frame;
            try { frame=await write(mode,plain,captioned); }
            catch(CaptionWriteFailed e) when(mode==CaptureMode.Both){
                frame=(e.Position,true,false);
                incomplete=true;
            }
            cancel.ThrowIfCancellationRequested();
            if(copy!=null){
                copy(frame.Subtitles?captioned:plain);
                return new([],frame.Subtitles,false);
            }
            string clock=PlaybackTime.Clock(frame.Position).Replace(':','-');
            string stamp=$"{Name(item.Title)} {Name(item.EpisodeLabel)} {clock} {timestamp??DateTime.Now:yyyyMMdd-HHmmss-fff}";
            var shots=new List<PlayerCapture>(2);
            void Publish(string staged,bool subtitles){
                string path=Path.Combine(folder,stamp+(subtitles?" 带字幕.png":" 原画.png"));
                File.Move(staged,path);
                shots.Add(new(item,frame.Position,path,subtitles));
            }
            if(frame.Clean)Publish(plain,false);
            if(frame.Subtitles){
                try{Publish(captioned,true);}
                catch(Exception e) when(shots.Count==1 && e is IOException or UnauthorizedAccessException){
                    incomplete=true;
                }
            }
            // Only two published files from this single frame read share a token.
            if(shots.Count==2){
                string token=Guid.NewGuid().ToString("N");
                for(int i=0;i<shots.Count;i++)shots[i]=shots[i] with{GroupId=token};
            }
            return new(shots,frame.Subtitles&&!incomplete,incomplete);
        }
        finally {
            foreach(string path in new[]{plain,captioned}){
                try{File.Delete(path);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            }
        }
    }
}
