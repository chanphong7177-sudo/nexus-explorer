namespace NexusExplorer.Services.Data;

/// <summary>
/// Local metadata persisted in SQLite. Milestone 1 stores favorites and recently visited
/// locations; later milestones add tags, notes and the search index to the same database.
/// </summary>
public interface IMetadataStore
{
    /// <summary>Raised (on a background thread) when favorites change.</summary>
    event EventHandler? FavoritesChanged;

    /// <summary>Raised (on a background thread) when recent locations change.</summary>
    event EventHandler? RecentChanged;

    Task InitializeAsync(CancellationToken cancellationToken = default);

    bool IsFavorite(string locationKey);
    Task<IReadOnlyList<StoredLocation>> GetFavoritesAsync(CancellationToken cancellationToken = default);
    Task AddFavoriteAsync(Location location, CancellationToken cancellationToken = default);
    Task RemoveFavoriteAsync(string locationKey, CancellationToken cancellationToken = default);

    Task RecordVisitAsync(Location location, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StoredLocation>> GetRecentAsync(int limit, CancellationToken cancellationToken = default);
    Task RemoveRecentAsync(string locationKey, CancellationToken cancellationToken = default);
    Task ClearRecentAsync(CancellationToken cancellationToken = default);
}
