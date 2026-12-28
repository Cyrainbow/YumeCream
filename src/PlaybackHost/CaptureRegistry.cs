using System.IO;

namespace AnimeDesk;

// Only the host converts a playback event into a verified source.
internal sealed class CaptureRegistry(LibraryState state,PlaybackQueue queue,string root,GalleryArchive gallery)
{
    Capture Describe(PlayerCapture data)
    {
        var entry=queue.Resolve(state,data.Item)??throw new InvalidOperationException("视频归属已变化。");
        var path=Path.GetRelativePath(root,data.Path);
        if(Path.IsPathRooted(path)||path==".."||path.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
            throw new InvalidDataException("截图不在资料目录内。");
        return new(){
            SeasonId=queue.Season.Id,EpisodeId=entry.Episode.Id,FileId=entry.File.Id,
            Position=data.Position,Path=path,Subtitles=data.Subtitles
        };
    }

    internal void Register(PlayerCapture data)=>gallery.Register(Describe(data));
    internal bool ToggleFavorite(PlayerCapture data)=>gallery.ToggleFavorite(Describe(data));

    // Returning from a screenshot requires that exact cut. Never select the
    // current default or fall back to a file which only shares the old path.
    internal static (Season Season,Episode Episode,MediaFile File)? ResolveReplay(
        IEnumerable<Season> seasons,GalleryArchive archive,GalleryItem item)
    {
        if(!archive.IsCurrent(item)||string.IsNullOrEmpty(item.SeasonId)||
           string.IsNullOrEmpty(item.EpisodeId)||string.IsNullOrEmpty(item.FileId))return null;
        if(seasons.Where(s=>s.Id==item.SeasonId).Take(2).ToArray() is not [var season]||
           season.Episodes.Where(e=>e.Id==item.EpisodeId).Take(2).ToArray() is not [var episode]||
           episode.Files.Where(f=>f.Id==item.FileId).Take(2).ToArray() is not [var file]||
           file.Problem!=""||string.IsNullOrWhiteSpace(file.Path))return null;
        return (season,episode,file);
    }
}
