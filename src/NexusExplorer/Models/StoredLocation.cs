namespace NexusExplorer.Models;

/// <summary>A location persisted in the metadata store (favorite or recent entry).</summary>
public sealed record StoredLocation(Location Location, DateTimeOffset Timestamp, int VisitCount);
