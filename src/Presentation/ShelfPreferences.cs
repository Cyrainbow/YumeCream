namespace AnimeDesk;

// Shelf edits share the existing delayed preference save with other view
// settings. The filter dialog's draft is separate until the user applies it.
internal sealed class ShelfPreferences(Settings prefs,Action saveSoon)
{
    internal void ToggleGroup(){prefs.Group=!prefs.Group;saveSoon();}
    internal void Sort(string value){prefs.Sort=value;saveSoon();}
    internal void SetFilters(Dictionary<string,string> value){prefs.Filters=value;saveSoon();}

    // The import journal rolls the media back if save fails. Restore the very
    // same filter dictionary too, without queuing a second settings write.
    internal void SaveImport(Action save)
    {
        if(prefs.Filters.Count==0){save();return;}
        var change=new PreferenceChange<Dictionary<string,string>>(prefs.Filters,value=>prefs.Filters=value,save);
        change.Apply([]);
    }
}
