namespace AnimeDesk;

// libmpv includes an entry ID on START_FILE and END_FILE, but not on
// FILE_LOADED or SEEK. A path is not an identity when rapidly reopening a file.
internal sealed class PlaybackEvents
{
    internal enum Step { Ignore, Ready, RetrySoftware, Failed, Seek, Restart }
    internal long? Requested {get;private set;}
    internal long? Active {get;private set;}

    internal void Expect(long? entry)
    {
        Requested=entry;
        Active=null;
    }

    internal Step Route(MpvClient.Signal signal,bool opening,bool loaded,bool canRetry)
    {
        if(Requested==null||(!opening&&!loaded))return Step.Ignore;
        if(signal.Id==MpvClient.Event.StartFile){
            Active=signal.Entry;
            return Step.Ignore;
        }
        if(signal.Id==MpvClient.Event.EndFile){
            if(signal.Entry!=Requested||signal.Reason!=MpvClient.EndReason.Error)return Step.Ignore;
            return opening&&canRetry&&signal.Error is -15 or -16?Step.RetrySoftware:Step.Failed;
        }
        if(Active!=Requested)return Step.Ignore;
        return signal.Id switch{
            MpvClient.Event.FileLoaded when opening=>Step.Ready,
            MpvClient.Event.Seek when loaded=>Step.Seek,
            MpvClient.Event.Restart when loaded=>Step.Restart,
            _=>Step.Ignore
        };
    }
}
