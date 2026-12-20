using System.Text.Json;
using StremioXboxPrototype.Models;

namespace StremioXboxPrototype.Services;

/// <summary>
/// Keeps the last downloaded Home catalog on the device so Home can appear instantly
/// at startup, then refresh in the background. Only catalog metadata is stored;
/// stream URLs and account data never go here.
/// </summary>
public static class CatalogCache
{
    // Older snapshots are still shown (better than an empty screen) but always refreshed.
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);

    private static string? _folderOverride;

    /// <summary>Tests point the cache at a temporary folder instead of app storage.</summary>
    internal static string Folder
    {
        get => _folderOverride ?? Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path;
        set => _folderOverride = value;
    }

    private static string PathFor(string type) =>
        System.IO.Path.Combine(Folder, $"home-catalog-{type}.json");

    public static async Task<IReadOnlyList<MetaItem>?> ReadAsync(string type, DateTimeOffset now)
    {
        try
        {
            var path = PathFor(type);
            var info = new System.IO.FileInfo(path);
            if (!info.Exists || now - info.LastWriteTimeUtc > MaxAge) return null;
            // File IO and parsing run off the UI thread so startup stays smooth.
            return await Task.Run(() =>
            {
                using var stream = System.IO.File.OpenRead(path);
                var items = JsonSerializer.Deserialize(stream, StremioJsonContext.Default.ListMetaItem);
                return items is { Count: > 0 } ? (IReadOnlyList<MetaItem>)items : null;
            });
        }
        catch (Exception exception)
        {
            DiagnosticsService.Current.Warn("catalog-cache", $"Ignoring unreadable {type} cache: {exception.Message}");
            return null;
        }
    }

    public static async Task WriteAsync(string type, IReadOnlyList<MetaItem> items)
    {
        if (items.Count == 0) return;
        try
        {
            // Store only what the cards need; full metadata (videos, cast) is fetched on demand.
            var trimmed = items.Select(item => new MetaItem
            {
                Id = item.Id,
                Type = item.Type,
                Name = item.Name,
                Poster = item.Poster,
                Background = item.Background,
                Description = item.Description,
                ReleaseInfo = item.ReleaseInfo,
                ImdbRating = item.ImdbRating,
                Runtime = item.Runtime,
                Genres = item.Genres
            }).ToList();
            var path = PathFor(type);
            await Task.Run(() =>
            {
                var json = JsonSerializer.Serialize(trimmed, StremioJsonContext.Default.ListMetaItem);
                var temporary = path + ".tmp";
                System.IO.File.WriteAllText(temporary, json);
                System.IO.File.Move(temporary, path, overwrite: true);
            });
        }
        catch (Exception exception)
        {
            DiagnosticsService.Current.Warn("catalog-cache", $"Could not save {type} cache: {exception.Message}");
        }
    }
}
