namespace AnimeDesk;

// One recorder per queue. Normal playback and silent playback report through
// this same path. Frame previews and screenshots have no reason to use it.
internal sealed class WatchRecorder
{
    readonly LibraryState state;
    readonly PlaybackQueue queue;
    readonly Action<Season,WatchSession> checkpoint;
    readonly Action save;
    readonly Dictionary<string,WatchSession> sessions=new();
    readonly bool privacy;

    internal WatchRecorder(LibraryState state,PlaybackQueue queue,bool privacy,PlaybackPoint? resume,
        Action<Season,WatchSession> checkpoint,Action save)
    {
        this.state=state;
        this.queue=queue;
        this.privacy=privacy;
        this.checkpoint=checkpoint;
        this.save=save;
        if(!privacy&&resume!=null&&resume.FileId==queue.Start.File.Id&&
            state.History.FirstOrDefault(h=>h.Id==resume.SessionId&&h.FileId==resume.FileId&&
                h.SeasonId==queue.Season.Id&&h.EpisodeId==queue.Start.Episode.Id&&h.Round==queue.Round) is {} existing)
            sessions.Add(existing.Id,existing);
    }

    internal void Report(PlayerProgress data)
    {
        if(privacy||state.Prefs.Private||queue.Resolve(state,data.Item) is not {} entry)return;
        var (episode,file)=entry;
        var season=queue.Season;
        // Bind even the first zero-second sample. A rewatch invalidates the
        // whole queue, including samples that have not yet reached history.
        if(queue.Round!=season.Round||string.IsNullOrEmpty(data.SessionId)||
            !double.IsFinite(data.To)||data.To<0||!double.IsFinite(data.Position)||data.Position<0)return;
        if(!sessions.TryGetValue(data.SessionId,out var session)){
            // Only the validated handoff above may continue an existing row.
            if(state.History.Any(h=>h.Id==data.SessionId))return;
            session=new(){Id=data.SessionId,Round=queue.Round,SeasonId=season.Id,EpisodeId=episode.Id,FileId=file.Id};
            sessions.Add(data.SessionId,session);
        }
        if(session.Round!=season.Round||session.SeasonId!=season.Id||
            session.FileId!=file.Id||session.EpisodeId!=episode.Id)return;
        Watch.Update(state,season,episode,file,session,data.From,data.To,data.Duration,data.Elapsed);
        if(data.Position!=data.To)Watch.Update(state,season,episode,file,session,data.Position,data.Position,data.Duration,0);
        file.EndedNaturally=data.Ended;
        if(!data.Flush)return;
        // Do not bring deleted history back with an incremental checkpoint.
        if(session.Seconds>0&&!state.History.Contains(session))save();
        else checkpoint(season,session);
    }
}
