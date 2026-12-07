namespace NexusExplorer.Services.Navigation;

/// <summary>Back / forward history for one browser tab.</summary>
public sealed class NavigationHistory
{
    private const int MaxEntries = 100;
    private readonly List<Location> _back = [];
    private readonly List<Location> _forward = [];

    public Location? Current { get; private set; }
    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    /// <summary>Records a new location. Navigating to the current location is a no-op.</summary>
    public void Navigate(Location location)
    {
        if (Current is not null)
        {
            if (Current.IsSameAs(location))
            {
                Current = location;
                return;
            }

            _back.Add(Current);
            if (_back.Count > MaxEntries)
            {
                _back.RemoveAt(0);
            }
        }

        _forward.Clear();
        Current = location;
    }

    public Location? GoBack()
    {
        if (!CanGoBack)
        {
            return null;
        }

        _forward.Add(Current!);
        Current = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        return Current;
    }

    public Location? GoForward()
    {
        if (!CanGoForward)
        {
            return null;
        }

        _back.Add(Current!);
        Current = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        return Current;
    }
}
