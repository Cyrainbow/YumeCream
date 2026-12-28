namespace AnimeDesk;

// Commit before triggering side effects (theme, tray, watchers, cancellation).
internal sealed class PreferenceChange<T>(T initial,Action<T> assign,Action save)
{
    T committed=initial;
    internal void Apply(T value)
    {
        try{assign(value);save();committed=value;}
        catch{assign(committed);throw;}
    }
}
