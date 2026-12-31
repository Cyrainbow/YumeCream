using System.IO;

namespace AnimeDesk;

// Only the host converts a playback event into a verified source.
internal sealed class CaptureRegistry(LibraryState state,PlaybackQueue queue,string root,GalleryArchive gallery,string storageRoot="")
{
    Capture Describe(PlayerCapture data)
    {
        var entry=queue.Resolve(state,data.Item)??throw new InvalidOperationException("视频归属已变化。");
        if(!Path.IsPathFullyQualified(data.Path))throw new InvalidDataException("截图路径无效。");
        var relative=Path.GetRelativePath(GalleryPaths.Shots(root,storageRoot),data.Path);
        if(Path.IsPathRooted(relative))throw new InvalidDataException("截图不在所选目录内。");
        var path=Path.Combine("shots",relative);
        GalleryPaths.Resolve(root,storageRoot,path);
        return new(){
            SeasonId=queue.Season.Id,EpisodeId=entry.Episode.Id,FileId=entry.File.Id,
            Position=data.Position,Path=path,StorageRoot=storageRoot,Subtitles=data.Subtitles,GroupId=data.GroupId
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
           file.Pending||file.Problem!=""||string.IsNullOrWhiteSpace(file.Path))return null;
        return (season,episode,file);
    }
}
