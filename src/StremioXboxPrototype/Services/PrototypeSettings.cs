using System.Text.Json;
using StremioXboxPrototype.Models;
using Windows.Storage;

namespace StremioXboxPrototype.Services;

public static class PrototypeSettings
{
    // Tailscale Serve only answers on HTTPS for this host; plain HTTP is refused.
    public const string DefaultStreamingServiceUrl = "https://stremio.tail2b8f8b.ts.net/";
    private const string PreviousTailnetHttpStreamingServiceUrl = "http://stremio.tail2b8f8b.ts.net/";
    private const string PreviousTailnetHostStreamingServiceUrl = "https://stremio-server.tail2b8f8b.ts.net/";
    private const string PreviousTailnetStreamingServiceUrl = "http://100.108.169.88:11346/";
    private const string PreviousHostedStreamingServiceUrl = "https://watchstream-stremio-server.onrender.com/";
    private const string LegacyStreamingServiceUrl = "http://192.168.1.103:32768/";
    private const string StreamAddonsKey = "StreamAddons";
    private const string LibraryKey = "Library";
    public static string? ActiveAccountId { get; set; }
    private const string RemovedAddonUrlsKey = "RemovedAddonUrls";
    private const string StreamingServiceUrlKey = "StreamingServiceUrl";
    private const string PosterAnimationsKey = "PosterAnimations";
    private const string StreamingCacheKey = "StreamingCache";
    private const string LocalFilesAddonKey = "LocalFilesAddon";
    private const string RemoteHttpsKey = "RemoteHttps";
    private const string TorrentProfileKey = "TorrentProfile";

    public static string? GetSelectedEpisode(string seriesId) =>
        ApplicationData.Current.LocalSettings.Values[AccountKey("Episode:" + seriesId, null)] as string;

    public static void SaveSelectedEpisode(string seriesId, string videoId) =>
        ApplicationData.Current.LocalSettings.Values[AccountKey("Episode:" + seriesId, null)] = videoId;

    public static string GetStreamingCache() =>
        ApplicationData.Current.LocalSettings.Values[StreamingCacheKey] as string ?? "2GB";

    public static void SetStreamingCache(string value) =>
        ApplicationData.Current.LocalSettings.Values[StreamingCacheKey] = value;

    public static bool GetLocalFilesAddonEnabled() =>
        ApplicationData.Current.LocalSettings.Values[LocalFilesAddonKey] as bool? ?? false;

    public static void SetLocalFilesAddonEnabled(bool enabled) =>
        ApplicationData.Current.LocalSettings.Values[LocalFilesAddonKey] = enabled;

    public static string GetRemoteHttpsMode() =>
        ApplicationData.Current.LocalSettings.Values[RemoteHttpsKey] as string ?? "Disabled";

    public static void SetRemoteHttpsMode(string value) =>
        ApplicationData.Current.LocalSettings.Values[RemoteHttpsKey] = value;

    public static string GetTorrentProfile() =>
        ApplicationData.Current.LocalSettings.Values[TorrentProfileKey] as string ?? "Default";

    public static void SetTorrentProfile(string value) =>
        ApplicationData.Current.LocalSettings.Values[TorrentProfileKey] = value;

    public static bool GetPosterAnimationsEnabled() =>
        ApplicationData.Current.LocalSettings.Values[PosterAnimationsKey] as bool? ?? true;

    public static void SetPosterAnimationsEnabled(bool enabled) =>
        ApplicationData.Current.LocalSettings.Values[PosterAnimationsKey] = enabled;
    private const string ProfileEmailKey = "ProfileEmail";
    private const string ProfileIdKey = "ProfileId";
    private const string ProfileAvatarKey = "ProfileAvatar";
    private const string ProfileAvatarValidKey = "ProfileAvatarValid";
    private const string ProfileAddonCountKey = "ProfileAddonCount";
    private static readonly object LargeSettingLock = new();

    public static AccountProfileCache? GetProfileCache()
    {
        try
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            var email = settings[ProfileEmailKey] as string;
            if (string.IsNullOrWhiteSpace(email)) return null;
            var id = settings[ProfileIdKey] as string ?? "";
            var count = settings[ProfileAddonCountKey] as int? ?? 0;
            string? avatar = null;
            try
            {
                // Missing validity flag indicates a legacy cache; false means a
                // previous write/clear failed and its old avatar must not be reused.
                if (settings[ProfileAvatarValidKey] as bool? != false)
                    avatar = ReadLargeSetting(ProfileAvatarKey);
            }
            catch (Exception exception) when (IsAccountStorageException(exception))
            {
                WarnAccountStorage("Could not read cached profile avatar", exception);
            }
            return new AccountProfileCache(email, id, avatar, count);
        }
        catch (Exception exception) when (IsAccountStorageException(exception))
        {
            WarnAccountStorage("Could not read cached account profile", exception);
            return null;
        }
    }

    public static void SaveProfileCache(AccountProfileCache profile)
    {
        try
        {
            var settings = ApplicationData.Current.LocalSettings.Values;
            // Invalidate first to prevent showing the previous account's avatar if
            // writing a new profile fails. The avatar is optional, not a credential.
            settings[ProfileAvatarValidKey] = false;
            settings[ProfileEmailKey] = profile.Email;
            settings[ProfileIdKey] = profile.Id;
            settings[ProfileAddonCountKey] = profile.AddonCount;
            WriteLargeSetting(ProfileAvatarKey, profile.Avatar ?? "");
            settings[ProfileAvatarValidKey] = true;
        }
        catch (Exception exception) when (IsAccountStorageException(exception))
        {
            WarnAccountStorage("Could not save cached account profile", exception);
        }
    }

    public static void ClearProfileCache()
    {
        try
        {
            // Remove the visible account identity before attempting optional file cleanup.
            var settings = ApplicationData.Current.LocalSettings.Values;
            settings.Remove(ProfileEmailKey);
            settings.Remove(ProfileIdKey);
            settings.Remove(ProfileAddonCountKey);
            settings[ProfileAvatarValidKey] = false;
            ClearLargeSetting(ProfileAvatarKey);
            settings.Remove(ProfileAvatarValidKey);
        }
        catch (Exception exception) when (IsAccountStorageException(exception))
        {
            WarnAccountStorage("Could not completely clear cached profile", exception);
        }
    }

    internal static bool IsAccountStorageException(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or
            System.Runtime.InteropServices.COMException or InvalidOperationException;

    private static void WarnAccountStorage(string message, Exception exception) =>
        // The exception may contain a path or credential-bearing URL; log only its type.
        DiagnosticsService.Current.Warn("account-storage", $"{message} ({exception.GetType().Name}).");

    private static string AccountPrefix(string? accountId) =>
        accountId is null ? "" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(accountId))) + "-";

    private static string AccountKey(string key, string? accountId) =>
        AccountPrefix(accountId ?? ActiveAccountId) + key;

    // Windows limits each LocalSettings value to 8 KB. Keep variable-size account
    // data in app-local files instead, retaining the existing per-account keys.
    private static string? ReadLargeSetting(string key)
    {
        lock (LargeSettingLock)
        {
            var path = LibraryFilePath(key + ".txt");
            // File.Exists hides access failures. Only an actually absent file may
            // fall back to the legacy value; unreadable data must stop mutations.
            try { return System.IO.File.ReadAllText(path); }
            catch (FileNotFoundException) { }

            var legacy = ApplicationData.Current.LocalSettings.Values[key] as string;
            if (legacy is null) return null;
            // Remove the old setting only after its atomic replacement succeeds.
            WriteLargeSetting(key, legacy);
            return legacy;
        }
    }

    private static void WriteLargeSetting(string key, string value)
    {
        lock (LargeSettingLock)
        {
            WriteAtomically(LibraryFilePath(key + ".txt"), value);
            ApplicationData.Current.LocalSettings.Values.Remove(key);
        }
    }

    private static void ClearLargeSetting(string key)
    {
        lock (LargeSettingLock)
        {
            // Clear legacy data first so a deleted file cannot resurrect old values.
            ApplicationData.Current.LocalSettings.Values.Remove(key);
            System.IO.File.Delete(LibraryFilePath(key + ".txt"));
        }
    }

    public static IReadOnlyList<AddonEndpoint> GetStreamAddons(string? accountId = null)
    {
        return ParseStreamAddons(GetStreamAddonText(accountId));
    }

    // Display-only callers may degrade gracefully. Sync and edit callers must use
    // GetStreamAddons so a failed read is never interpreted as an empty collection.
    public static bool TryGetStreamAddons(out IReadOnlyList<AddonEndpoint> addons)
    {
        try
        {
            addons = GetStreamAddons();
            return true;
        }
        catch (Exception exception) when (IsAccountStorageException(exception))
        {
            WarnAccountStorage("Could not read saved stream add-ons", exception);
            addons = Array.Empty<AddonEndpoint>();
            return false;
        }
    }

    public static IReadOnlyList<AddonEndpoint> ParseStreamAddons(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<AddonEndpoint>();

        return raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => Uri.TryCreate(line, UriKind.Absolute, out var uri) &&
                           uri.Scheme == Uri.UriSchemeHttps)
            .Select((line, index) => new AddonEndpoint($"Configured add-on {index + 1}", new Uri(line)))
            .ToList();
    }

    public static string GetStreamAddonText(string? accountId = null) =>
        ReadLargeSetting(AccountKey(StreamAddonsKey, accountId)) ?? "";

    public static void SetStreamAddonText(string value, string? accountId = null) =>
        WriteLargeSetting(AccountKey(StreamAddonsKey, accountId), value.Trim());

    public static void SetStreamAddons(IEnumerable<AddonEndpoint> addons, string? accountId = null) =>
        SetStreamAddonText(string.Join(Environment.NewLine, addons.Select(addon => addon.ManifestUri.AbsoluteUri)), accountId);

    public static HashSet<string> GetRemovedAddonUrls(string? accountId = null)
    {
        var raw = ReadLargeSetting(AccountKey(RemovedAddonUrlsKey, accountId));
        if (raw is null) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var urls = JsonSerializer.Deserialize(raw, StremioJsonContext.Default.ListString)
                ?? throw new JsonException("Missing removal queue.");
            return urls.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException exception)
        {
            // Do not silently discard pending removals and accidentally restore
            // providers from the server when the persisted queue is damaged.
            throw new IOException("The saved add-on removal queue could not be read.", exception);
        }
    }

    public static void MarkAddonRemoved(string url, string? accountId = null)
    {
        var removed = GetRemovedAddonUrls(accountId);
        removed.Add(url.TrimEnd('/'));
        WriteLargeSetting(AccountKey(RemovedAddonUrlsKey, accountId),
            JsonSerializer.Serialize(removed.ToList(), StremioJsonContext.Default.ListString));
    }

    public static void ClearRemovedAddon(string url, string? accountId = null)
    {
        var removed = GetRemovedAddonUrls(accountId);
        removed.Remove(url.TrimEnd('/'));
        WriteLargeSetting(AccountKey(RemovedAddonUrlsKey, accountId),
            JsonSerializer.Serialize(removed.ToList(), StremioJsonContext.Default.ListString));
    }

    public static void ClearRemovedAddons(string accountId) =>
        ClearLargeSetting(AccountKey(RemovedAddonUrlsKey, accountId));

    public static string GetStreamingServiceUrlText()
    {
        var saved = ApplicationData.Current.LocalSettings.Values[StreamingServiceUrlKey] as string;
        if (saved is null) return DefaultStreamingServiceUrl;

        // Migrate previous defaults while preserving custom servers and an explicit disconnect.
        var normalized = saved.Trim().TrimEnd('/') + "/";
        if (string.Equals(normalized, LegacyStreamingServiceUrl, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, PreviousHostedStreamingServiceUrl, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, PreviousTailnetStreamingServiceUrl, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, PreviousTailnetHostStreamingServiceUrl, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, PreviousTailnetHttpStreamingServiceUrl, StringComparison.OrdinalIgnoreCase))
        {
            ApplicationData.Current.LocalSettings.Values[StreamingServiceUrlKey] = DefaultStreamingServiceUrl;
            return DefaultStreamingServiceUrl;
        }

        return saved;
    }

    public static Uri? GetStreamingServiceUrl()
    {
        var value = GetStreamingServiceUrlText().Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return null;
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    public static void SetStreamingServiceUrl(Uri uri) =>
        ApplicationData.Current.LocalSettings.Values[StreamingServiceUrlKey] = uri.AbsoluteUri.TrimEnd('/') + "/";

    public static void ClearStreamingServiceUrl() =>
        ApplicationData.Current.LocalSettings.Values[StreamingServiceUrlKey] = "";

    private static string LibraryFilePath(string fileName) =>
        System.IO.Path.Combine(ApplicationData.Current.LocalFolder.Path, fileName);

    private static IReadOnlyList<MetaItem> ReadLibraryFile(string fileName, string legacyKey)
    {
        var path = LibraryFilePath(fileName);
        // File.Exists hides access failures. Only an actually absent file may
        // fall back to the legacy value; unreadable data must stop mutations.
        string? json = null;
        try { json = System.IO.File.ReadAllText(path); }
        catch (FileNotFoundException) { }

        if (json is not null)
            return ParseLibraryJson(json, fileName);

        // Migrate older builds' LocalSettings values once. Large libraries are
        // stored in LocalFolder files from this build onward (LocalSettings has a small value limit).
        var legacy = ApplicationData.Current.LocalSettings.Values[legacyKey] as string;
        if (string.IsNullOrWhiteSpace(legacy)) return Array.Empty<MetaItem>();
        var migrated = ParseLibraryJson(legacy, fileName);
        // Remove the old setting only after its atomic replacement succeeds.
        WriteLibraryFile(fileName, migrated);
        ApplicationData.Current.LocalSettings.Values.Remove(legacyKey);
        return migrated;
    }

    private static IReadOnlyList<MetaItem> ParseLibraryJson(string json, string fileName)
    {
        try
        {
            return JsonSerializer.Deserialize(json, StremioJsonContext.Default.ListMetaItem)
                ?? throw new JsonException("Missing library.");
        }
        catch (JsonException exception)
        {
            // Do not treat a damaged library as empty and then overwrite the saved file.
            throw new IOException($"The saved library in {fileName} could not be read.", exception);
        }
    }

    private static void WriteLibraryFile(string fileName, IEnumerable<MetaItem> items)
    {
        var path = LibraryFilePath(fileName);
        var json = JsonSerializer.Serialize(items, StremioJsonContext.Default.ListMetaItem);
        WriteAtomically(path, json);
    }

    private static void WriteAtomically(string path, string json)
    {
        var temporaryPath = path + ".tmp";
        System.IO.File.WriteAllText(temporaryPath, json);
        System.IO.File.Move(temporaryPath, path, overwrite: true);
    }

    internal static AccountLibrary ReadAccountLibrary(string accountId)
    {
        var path = LibraryFilePath(AccountPrefix(accountId) + "library.json");
        return System.IO.File.Exists(path)
            ? JsonSerializer.Deserialize(System.IO.File.ReadAllText(path), StremioJsonContext.Default.AccountLibrary)
                ?? new AccountLibrary()
            : new AccountLibrary();
    }

    internal static void SaveAccountLibrary(string accountId, AccountLibrary library)
    {
        var path = LibraryFilePath(AccountPrefix(accountId) + "library.json");
        WriteAtomically(path, JsonSerializer.Serialize(library, StremioJsonContext.Default.AccountLibrary));
    }

    public static IReadOnlyList<MetaItem> GetLibrary()
    {
        if (ActiveAccountId is not { } accountId)
            return ReadLibraryFile("library.json", LibraryKey);

        var library = ReadAccountLibrary(accountId);
        var editedIds = library.Pending.Select(edit => edit.Item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return library.Pending.Where(edit => !edit.Removed).Select(edit => edit.Item)
            .Concat(library.Items.Where(item => !editedIds.Contains(item.Id))).ToList();
    }

    // Display-only callers may degrade gracefully. Edit callers must use
    // GetLibrary so a failed read is never interpreted as an empty collection.
    public static bool TryGetLibrary(out IReadOnlyList<MetaItem> items)
    {
        try
        {
            items = GetLibrary();
            return true;
        }
        catch (Exception exception) when (IsAccountStorageException(exception))
        {
            DiagnosticsService.Current.Warn("library", $"Could not read saved library ({exception.GetType().Name}).");
            items = Array.Empty<MetaItem>();
            return false;
        }
    }

    public static bool IsInLibrary(string id) => GetLibrary().Any(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));

    private static ApplicationDataContainer WatchHistory
    {
        get
        {
            var container = ApplicationData.Current.LocalSettings.CreateContainer(
                AccountKey("WatchHistory", null), ApplicationDataCreateDisposition.Always);
            if (ActiveAccountId is not null)
                MigrateLegacyWatchHistory(container);
            return container;
        }
    }

    // Older builds stored Continue Watching in one unscoped container. Copy that
    // history onto the first account that reads it so signed-in users keep resume
    // positions, then clear the shared container so another account cannot see it.
    private static void MigrateLegacyWatchHistory(ApplicationDataContainer accountHistory)
    {
        if (accountHistory.Values.Count > 0) return;
        var legacy = ApplicationData.Current.LocalSettings.CreateContainer("WatchHistory", ApplicationDataCreateDisposition.Always);
        if (legacy.Values.Count == 0) return;
        foreach (var pair in legacy.Values)
            accountHistory.Values[pair.Key] = pair.Value;
        foreach (var key in legacy.Values.Keys.ToList())
            legacy.Values.Remove(key);
    }

    public static IReadOnlyList<WatchProgress> GetWatchHistory()
    {
        // Ignore corrupt or incomplete entries independently so one bad value
        // cannot hide the rest of the shelf. Very short starts are not history.
        var history = new List<WatchProgress>();
        foreach (var value in WatchHistory.Values.Values.OfType<string>())
        {
            try
            {
                var progress = JsonSerializer.Deserialize(value, StremioJsonContext.Default.WatchProgress);
                if (progress?.Item is not null && !string.IsNullOrWhiteSpace(progress.Item.Id) &&
                    !string.IsNullOrWhiteSpace(progress.VideoId) && double.IsFinite(progress.PositionSeconds) &&
                    double.IsFinite(progress.DurationSeconds) && progress.PositionSeconds >= 10 &&
                    progress.DurationSeconds > progress.PositionSeconds && progress.Percent < 95)
                    history.Add(progress);
            }
            catch (JsonException) { }
        }
        return history.OrderByDescending(item => item.UpdatedAt).Take(12).ToList();
    }

    // Display-only callers may degrade gracefully. Resume and prune callers must
    // use GetWatchHistory so a failed read is never treated as empty history.
    public static bool TryGetWatchHistory(out IReadOnlyList<WatchProgress> history)
    {
        try
        {
            history = GetWatchHistory();
            return true;
        }
        catch (Exception exception) when (IsAccountStorageException(exception))
        {
            DiagnosticsService.Current.Warn("watch-history", $"Could not read saved watch history ({exception.GetType().Name}).");
            history = Array.Empty<WatchProgress>();
            return false;
        }
    }

    public static WatchProgress? GetWatchProgress(string type, string id, string videoId) =>
        GetWatchHistory().FirstOrDefault(progress => progress.Item.Type == type &&
            progress.Item.Id == id && progress.VideoId == videoId);

    public static void SaveWatchProgress(MetaItem item, string videoId, double position, double duration, bool completed = false)
    {
        // Store only title identity and artwork, never expiring or credential-bearing
        // stream URLs. One bounded value per title avoids LocalSettings' string limit.
        try
        {
            // Key by title rather than episode: a series occupies one shelf card,
            // while VideoId remembers which episode should resume.
            var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes($"{item.Type}/{item.Id}")));
            if (!double.IsFinite(position) || !double.IsFinite(duration)) return;
            // Treat the final 5% as finished to avoid keeping end credits on Home.
            // The explicit flag also handles players that reset position at EOF.
            if (completed || (duration > 0 && position / duration >= 0.95))
            {
                WatchHistory.Values.Remove(key);
                return;
            }
            // Preserve previous progress when opening fails or duration is unknown.
            if (position < 10 || duration <= position) return;
            var snapshot = new MetaItem { Id = item.Id, Type = item.Type, Name = item.Name,
                Poster = item.Poster, ReleaseInfo = item.ReleaseInfo };
            var progress = new WatchProgress(snapshot, videoId, position, duration, DateTimeOffset.UtcNow);
            WatchHistory.Values[key] = JsonSerializer.Serialize(progress, StremioJsonContext.Default.WatchProgress);
            // Prune storage as well as the displayed list to keep history bounded.
            var keep = GetWatchHistory().Select(entry => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes($"{entry.Item.Type}/{entry.Item.Id}")))).ToHashSet();
            foreach (var stale in WatchHistory.Values.Keys.Where(value => !keep.Contains(value)).ToList())
                WatchHistory.Values.Remove(stale);
        }
        catch (Exception exception) { DiagnosticsService.Current.Warn("watch-history", "Could not save progress: " + exception.Message); }
    }

    public static bool ToggleLibrary(MetaItem item)
    {
        var library = GetLibrary().ToList();
        var existing = library.FindIndex(value => string.Equals(value.Id, item.Id, StringComparison.OrdinalIgnoreCase));
        var added = existing < 0;
        if (ActiveAccountId is { } accountId)
        {
            var state = ReadAccountLibrary(accountId);
            state.Pending.RemoveAll(edit => string.Equals(edit.Item.Id, item.Id, StringComparison.OrdinalIgnoreCase));
            state.Pending.Insert(0, new LibraryEdit(added ? item : library[existing], !added, Guid.NewGuid()));
            SaveAccountLibrary(accountId, state);
        }
        else
        {
            if (added) library.Insert(0, item);
            else library.RemoveAt(existing);
            WriteLibraryFile("library.json", library);
        }
        return added;
    }
}
