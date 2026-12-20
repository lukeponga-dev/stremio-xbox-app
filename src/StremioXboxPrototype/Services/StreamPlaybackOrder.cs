using StremioXboxPrototype.Models;

namespace StremioXboxPrototype.Services;

public static class StreamPlaybackOrder
{
    // Torrents with fewer seeders than this rarely start quickly enough on a TV.
    public const int HealthySeeders = 5;

    // Availability estimates only: add-on counts can be stale, and a direct
    // URL can still expire or contain a codec the device cannot decode.
    public static IEnumerable<StreamItem> Order(IEnumerable<StreamItem> streams) => streams
        .Select(stream => (Stream: stream, Key: Key(stream)))
        .OrderBy(item => item.Key)
        .Select(item => item.Stream);

    /// <summary>Negative when <paramref name="a"/> should play before <paramref name="b"/>.</summary>
    public static int Compare(StreamItem a, StreamItem b) => Key(a).CompareTo(Key(b));

    /// <summary>
    /// Ascending sort key: reliability tier, then higher quality, then more seeders, then smaller files.
    /// Reliability comes first so a 4K source with one seeder never outranks a healthy 1080p source.
    /// </summary>
    public static (int Tier, int Quality, long Seeds, long Size) Key(StreamItem stream)
    {
        var seeds = StreamSeederCount.Read(stream.AdditionalSources, stream.Description, stream.Title, stream.Name);
        var size = StreamFileSize.Read(stream) ?? long.MaxValue;
        var quality = StreamQuality.Rank(stream);
        var tier = stream.Resolution.Kind switch
        {
            StreamResolutionKind.NativeDirect => 0,
            StreamResolutionKind.RequiresStreamingService => seeds switch
            {
                >= HealthySeeders => 1,
                > 0 => 2,
                null => 3,
                _ => 4
            },
            _ => 5
        };
        var seedKey = stream.Resolution.Kind == StreamResolutionKind.RequiresStreamingService ? -(seeds ?? 0) : 0;
        return (tier, -quality, seedKey, size);
    }
}
