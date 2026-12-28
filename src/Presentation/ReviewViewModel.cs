namespace AnimeDesk;

// Debounced draft writes and explicit saves intentionally have different
// failure semantics. Keep the editor's text available for the next attempt.
internal sealed class ReviewViewModel(Season season,Action<Season> saveDraft,Action<Season> save)
{
    internal bool HasDraft=>season.DraftActive||season.Draft.Length>0;
    internal string Text=>HasDraft?season.Draft:season.Review;
    internal void Edit(string value)
    {
        season.Draft=value;
        season.DraftActive=true;
        saveDraft(season);
    }

    internal bool Commit(string value)
    {
        var old=(season.Review,season.ReviewUtc);
        season.Review=value;
        season.Draft="";
        season.DraftActive=false;
        season.ReviewUtc=DateTime.UtcNow;
        try{save(season);return true;}
        catch{
            (season.Review,season.ReviewUtc)=old;
            season.Draft=value;
            season.DraftActive=true;
            return false;
        }
    }
}
