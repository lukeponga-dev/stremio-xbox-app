using StremioXboxPrototype.Models;
using StremioXboxPrototype.Services;
using Windows.Storage;

var checks = 0;
using (var loginPayload = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(
    new StremioLoginRequest { Email = "user@example.com", Password = "password" },
    StremioJsonContext.Default.StremioLoginRequest)))
{
    Check(loginPayload.RootElement.GetProperty("email").GetString() == "user@example.com"
        && loginPayload.RootElement.GetProperty("password").GetString() == "password"
        && !loginPayload.RootElement.TryGetProperty("facebook", out _),
        "Stremio login uses the upstream email/password payload");
}
var clock = DateTimeOffset.UnixEpoch;
var cache = new BoundedCache<string, int>(2, TimeSpan.FromMinutes(30), () => clock);
cache.Set("a", 1);
cache.Set("b", 2);
Check(cache.TryGetValue("a", out var cachedA) && cachedA == 1, "Cache hit updates recency");
cache.Set("c", 3);
Check(!cache.TryGetValue("b", out _) && cache.TryGetValue("a", out _), "Cache evicts least recently used entry");
cache.Set("a", 4);
Check(cache.TryGetValue("a", out cachedA) && cachedA == 4, "Cache replaces existing value");
clock = clock.AddMinutes(30);
Check(!cache.TryGetValue("a", out _) && !cache.TryGetValue("c", out _), "Cache expires at deadline");

const string parent = "tt1234567";
var provider = new AddonEndpoint("test", new Uri("https://example.test/manifest.json"));
VideoItem Episode(string id, int? s, int? e) => new() { Id = id, Season = s, Episode = e };
var a = EpisodeIdentity.Resolve(parent, Episode(parent + ":1:1", 1, 1));
var b = EpisodeIdentity.Resolve(parent, Episode(parent + ":1:2", 1, 2));
Check(a == parent + ":1:1" && b == parent + ":1:2", "Exact episode identities");
Check(EpisodeIdentity.Resolve(parent, Episode(parent + ":0:1", 0, 1)) == parent + ":0:1", "Season zero special");
Check(EpisodeIdentity.Resolve(parent, Episode(parent + ":1:0", null, null)) is null, "Unconfirmed episode zero");
Check(EpisodeIdentity.Resolve(parent, Episode("tt9876543:1:1", 1, 1)) is null, "Foreign parent rejected");
Check(EpisodeIdentity.Resolve(parent, Episode(parent + ":1:2", 1, 3)) is null, "Conflicting metadata rejected");
int calls = 0;
var late = new TaskCompletionSource<IReadOnlyList<StreamItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
var published = new List<ProviderResult>();
Task<IReadOnlyList<StreamItem>> Fetch(AddonEndpoint endpoint, string id, CancellationToken token)
{
    calls++;
    return id == a ? late.Task : Task.FromResult<IReadOnlyList<StreamItem>>([new StreamItem { Name = id }]);
}
async Task Collect(string? id, CancellationToken token)
{
    await foreach (var result in StreamQueries.FetchAsync([provider], id, Fetch, TimeSpan.FromSeconds(5), token))
        published.Add(result);
}
await Collect(EpisodeIdentity.Resolve(parent, Episode("raw title", 1, 1)), default);
Check(calls == 0, "Invalid identity never reaches a provider");
using (var oldSelection = new CancellationTokenSource())
{
    var old = Collect(a, oldSelection.Token);
    oldSelection.Cancel();
    await Collect(b, default);
    late.SetResult([new StreamItem { Name = a }]);
    try { await old; } catch (OperationCanceledException) { }
}
Check(published.Count == 1 && published[0].VideoId == b && published[0].Streams.Single().Name == b,
    "Late episode A cannot publish after B becomes active");
var stalled = new TaskCompletionSource<IReadOnlyList<StreamItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
var statuses = new List<ProviderStatus>();
await foreach (var result in StreamQueries.FetchAsync(
    [provider, provider with { Name = "offline" }, provider with { Name = "empty" }], b,
    (endpoint, _, _) => endpoint.Name switch
    {
        "offline" => Task.FromException<IReadOnlyList<StreamItem>>(new HttpRequestException()),
        "empty" => Task.FromResult<IReadOnlyList<StreamItem>>([]),
        _ => stalled.Task
    }, TimeSpan.FromMilliseconds(50), default))
    statuses.Add(result.Status);
stalled.SetResult([]);
Check(statuses.Count == 3 && statuses.Distinct().Count() == 3, "Empty, failed, and timed-out providers stay distinct");

PrototypeSettings.SaveSelectedEpisode(parent, b!);
Check(PrototypeSettings.GetSelectedEpisode(parent) == b, "Episode choice persists independently of playback");
PrototypeSettings.ActiveAccountId = "separate-viewer";
Check(PrototypeSettings.GetSelectedEpisode(parent) is null, "Episode choice is scoped to viewer");
PrototypeSettings.ActiveAccountId = null;
var libraryItems = System.Text.Json.JsonSerializer.Deserialize("""
    [
        {"_id":"legacy","state":{"lastWatched":0}},
        {"_id":"empty","state":{"lastWatched":""}},
        {"_id":"modern","state":{"lastWatched":"2026-01-01T00:00:00Z"}},
        {"_id":"unwatched","state":{"lastWatched":null}}
    ]
    """, StremioJsonContext.Default.ListStremioLibraryItem)!;
Check(libraryItems.Count == 4 && libraryItems[0].State.LastWatched?.GetInt32() == 0
    && libraryItems[1].State.LastWatched?.GetString() == ""
    && libraryItems[2].State.LastWatched?.GetString() == "2026-01-01T00:00:00Z"
    && libraryItems[3].State.LastWatched is null,
    "Library sync accepts mixed last-watched values without dropping items");
var libraryChanges = new StremioDatastoreRequest { Changes = libraryItems };
using (var payload = System.Text.Json.JsonDocument.Parse(
    System.Text.Json.JsonSerializer.Serialize(libraryChanges, StremioJsonContext.Default.StremioDatastoreRequest)))
{
    Check(payload.RootElement.GetProperty("changes")[0].GetProperty("state").GetProperty("lastWatched").GetInt32() == 0,
        "Library edits preserve the remote last-watched value");
}
var candidatesByReliability = new[]
{
    new StreamItem { Title = "Seeders: 0 100 MB", Resolution = StreamResolution.Service("torrent") },
    new StreamItem { Title = "Unknown 200 MB", Resolution = StreamResolution.Service("torrent") },
    new StreamItem { Title = "Seeders: 5 400 MB", Resolution = StreamResolution.Service("torrent") },
    new StreamItem { Title = "Seeders: 50 2 GB", Resolution = StreamResolution.Service("torrent") },
    new StreamItem { Title = "Seeders: 50 1 GB", Resolution = StreamResolution.Service("torrent") },
    new StreamItem { Title = "Direct 3 GB", Resolution = StreamResolution.Direct(new Uri("https://example.test/video.mp4")) }
};
Check(StreamPlaybackOrder.Order(candidatesByReliability).Select(s => s.Title).SequenceEqual(new[]
{
    "Direct 3 GB", "Seeders: 50 1 GB", "Seeders: 50 2 GB", "Seeders: 5 400 MB", "Unknown 200 MB", "Seeders: 0 100 MB"
}), "Playback ranking prefers direct sources, healthy swarms, then size; unknown peers precede zero peers");
Check(StreamPlaybackOrder.Order(Array.Empty<StreamItem>()).Count() == 0, "Empty stream list sorts safely");
Check(StreamQuality.Rank("Torrentio\n4k HDR") == 4 && StreamQuality.Rank("Movie.2023.2160p.WEB") == 4 &&
      StreamQuality.Rank("1080p WEB-DL") == 3 && StreamQuality.Rank("720p") == 2 && StreamQuality.Rank("480p") == 1,
    "Quality rank reads common resolution tags");
Check(StreamQuality.Rank("Movie 2023 HDCAM 1080p") == StreamQuality.Low && StreamQuality.Rank("Movie TS 720p") == StreamQuality.Low,
    "Camera releases rank below every resolution");
Check(StreamQuality.Rank("Seeders: 1080 400 MB") == StreamQuality.Unknown && StreamQuality.Rank("DTS 5.1") == StreamQuality.Unknown,
    "Quality rank ignores bare numbers and DTS audio");
var candidatesByQuality = new[]
{
    new StreamItem { Title = "720p Seeders: 900", Resolution = StreamResolution.Service("torrent") },
    new StreamItem { Title = "4K Seeders: 2", Resolution = StreamResolution.Service("torrent") },
    new StreamItem { Title = "1080p Seeders: 40", Resolution = StreamResolution.Service("torrent") },
    new StreamItem { Title = "4K Seeders: 30", Resolution = StreamResolution.Service("torrent") },
    new StreamItem { Title = "CAM Seeders: 5000", Resolution = StreamResolution.Service("torrent") },
    new StreamItem { Title = "1080p Seeders: 300", Resolution = StreamResolution.Service("torrent") }
};
Check(StreamPlaybackOrder.Order(candidatesByQuality).Select(s => s.Title).SequenceEqual(new[]
{
    "4K Seeders: 30", "1080p Seeders: 300", "1080p Seeders: 40", "720p Seeders: 900", "CAM Seeders: 5000", "4K Seeders: 2"
}), "Healthy sources rank by quality then seeders; a weak 4K swarm never beats a healthy 1080p");
var ranked = new List<StreamItem>();
foreach (var stream in candidatesByQuality)
{
    var index = 0;
    while (index < ranked.Count && StreamPlaybackOrder.Compare(ranked[index], stream) <= 0) index++;
    ranked.Insert(index, stream);
}
Check(ranked.SequenceEqual(StreamPlaybackOrder.Order(candidatesByQuality)), "Incremental ranked insertion matches a full sort");
Check(StreamFileSize.Read(new StreamItem { Description = "1080p 👤 400 💾 1.5 GB" }) == 1500000000, "Reads add-on file size without confusing seeders or resolution");
Check(StreamFileSize.Read(new StreamItem { Title = "900 MiB" }) == 943718400, "Converts binary file-size units");
Check(StreamFileSize.Read(new StreamItem { Title = "2 GB", BehaviorHints = new StreamBehaviorHints { VideoSize = 123 } }) == 123, "Structured size takes precedence");
Check(StreamFileSize.Read(new StreamItem { Title = "1080p 5.1" }) is null, "Missing sizes remain unknown");
var sizes = new[] { new StreamItem { Title = "Unknown" }, new StreamItem { Title = "2 GB" }, new StreamItem { Title = "900 MB" } };
Check(sizes.OrderBy(s => StreamFileSize.Read(s) ?? long.MaxValue).Select(s => s.Title).SequenceEqual(new[] { "900 MB", "2 GB", "Unknown" }), "Smallest streams precede larger and unknown sizes");
using (var guess = System.Text.Json.JsonDocument.Parse("{}"))
{
    var create = new StremioTorrentCreateRequest
    {
        Torrent = new StremioTorrentIdentity { InfoHash = new string('a', 40) },
        GuessFileIdx = guess.RootElement.Clone()
    };
    var json = System.Text.Json.JsonSerializer.Serialize(create, StremioJsonContext.Default.StremioTorrentCreateRequest);
    using var payload = System.Text.Json.JsonDocument.Parse(json);
    Check(payload.RootElement.GetProperty("torrent").GetProperty("infoHash").GetString() == new string('a', 40), "Torrent create includes the torrent identity");
    Check(payload.RootElement.GetProperty("guessFileIdx").ValueKind == System.Text.Json.JsonValueKind.Object, "Unknown file requests server selection");
    Check(!payload.RootElement.TryGetProperty("peerSearch", out _), "No trackers preserves server default discovery");
}
PrototypeSettings.SetStreamAddonText("https://saved.example/manifest.json");
var candidates = PrototypeSettings.ParseStreamAddons("https://candidate.example/manifest.json\nhttp://invalid.example/manifest.json\ninvalid");
Check(candidates.Count == 1 && candidates[0].ManifestUri.Host == "candidate.example", "Only HTTPS add-on candidates are parsed");
Check(PrototypeSettings.GetStreamAddons().Single().ManifestUri.Host == "saved.example", "Parsing unvalidated candidates preserves saved add-ons");
Check(PrototypeSettings.ParseStreamAddons(null).Count == 0, "Null candidate input is empty");
PrototypeSettings.SetStreamAddonText("");
Check(PrototypeSettings.GetStreamAddons().Count == 0, "Explicit removal clears configured add-ons");

// Reproduce the reported Xbox sync error using a list far beyond the settings quota.
var localValues = ApplicationData.Current.LocalSettings.Values;
var legacyAccount = "legacy-addon-account";
var legacyPrefix = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
    System.Text.Encoding.UTF8.GetBytes(legacyAccount))) + "-";
const string legacyUrl = "https://legacy.example/manifest.json";
localValues[legacyPrefix + "StreamAddons"] = legacyUrl;
localValues[legacyPrefix + "RemovedAddonUrls"] = "[\"https://removed.example/manifest.json\"]";
Check(PrototypeSettings.GetStreamAddonText(legacyAccount) == legacyUrl &&
      !localValues.ContainsKey(legacyPrefix + "StreamAddons"), "Legacy add-ons migrate without losing data");
Check(PrototypeSettings.GetRemovedAddonUrls(legacyAccount).Count == 1 &&
      !localValues.ContainsKey(legacyPrefix + "RemovedAddonUrls"), "Legacy removals migrate without losing data");
PrototypeSettings.ClearRemovedAddons(legacyAccount);
Check(PrototypeSettings.GetRemovedAddonUrls(legacyAccount).Count == 0, "Cleared legacy removals do not reappear");

var syncClient = new StremioAccountClient();
var fixtureManifest = System.Text.Json.JsonSerializer.Deserialize("{\"name\":\"Test provider\",\"resources\":[\"stream\"]}",
    StremioJsonContext.Default.AddonManifest)!;
foreach (var index in Enumerable.Range(0, 40))
    syncClient.RemoteAddons.Add(new StremioAddonDescriptor
    {
        Manifest = fixtureManifest,
        TransportUrl = $"https://provider-{index}.example/{new string('a', 300)}/manifest.json"
    });
const string largeAccount = "large-addon-account";
Check(await AccountAddonSync.SyncAsync(syncClient, new StremioAddonClient(), largeAccount, "test", default) == 40,
    "Account sync succeeds with a large remote add-on collection");
Check(System.Text.Encoding.Unicode.GetByteCount(PrototypeSettings.GetStreamAddonText(largeAccount)) > 8192 &&
      PrototypeSettings.GetStreamAddons(largeAccount).Select(a => a.ManifestUri.AbsoluteUri)
          .SequenceEqual(syncClient.RemoteAddons.Select(a => a.TransportUrl)), "Large collection persists in full and in order");
Check(PrototypeSettings.GetStreamAddons("another-account").Count == 0, "Large collections remain account-scoped");
foreach (var addon in syncClient.RemoteAddons)
    PrototypeSettings.MarkAddonRemoved(addon.TransportUrl, largeAccount);
Check(PrototypeSettings.GetRemovedAddonUrls(largeAccount).Count == 40, "Large removal queue persists without truncation");
Check(await AccountAddonSync.SyncAsync(syncClient, new StremioAddonClient(), largeAccount, "test", default) == 0 &&
      syncClient.RemoteAddons.Count == 0 && PrototypeSettings.GetRemovedAddonUrls(largeAccount).Count == 0 &&
      PrototypeSettings.GetStreamAddons(largeAccount).Count == 0, "Sync clears large removal queue and persists an empty collection");

localValues["ProfileEmail"] = "legacy@example.test";
localValues["ProfileAvatar"] = "https://example.test/avatar.png";
Check(PrototypeSettings.GetProfileCache()?.Avatar == "https://example.test/avatar.png" &&
      !localValues.ContainsKey("ProfileAvatar"), "Legacy profile avatar migrates");
var largeProfile = new AccountProfileCache("test@example.test", largeAccount, "data:image/png;base64," + new string('A', 12000), 40);
PrototypeSettings.SaveProfileCache(largeProfile);
Check(PrototypeSettings.GetProfileCache() == largeProfile, "Large profile avatar survives cache write and read");
PrototypeSettings.ClearProfileCache();
Check(PrototypeSettings.GetProfileCache() is null && !File.Exists(Path.Combine(ApplicationData.Current.LocalFolder.Path, "ProfileAvatar.txt")),
    "Sign-out removes the migrated profile avatar");

// Directories at expected file paths simulate denied reads, replacements and deletes.
var avatarPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "ProfileAvatar.txt");
PrototypeSettings.SaveProfileCache(largeProfile);
File.Delete(avatarPath);
Directory.CreateDirectory(avatarPath);
DiagnosticsService.ExpectedWarnings = 1;
Check(PrototypeSettings.GetProfileCache() == largeProfile with { Avatar = null } &&
      DiagnosticsService.ExpectedWarnings == 0, "Unreadable avatar does not prevent account startup");
var replacementProfile = largeProfile with { Email = "replacement@example.test", Id = "replacement" };
DiagnosticsService.ExpectedWarnings = 1;
PrototypeSettings.SaveProfileCache(replacementProfile);
Check(PrototypeSettings.GetProfileCache() == replacementProfile with { Avatar = null } &&
      DiagnosticsService.ExpectedWarnings == 0, "Failed avatar replacement preserves identity without reusing stale avatar");
DiagnosticsService.ExpectedWarnings = 1;
PrototypeSettings.ClearProfileCache();
Check(PrototypeSettings.GetProfileCache() is null && DiagnosticsService.ExpectedWarnings == 0,
    "Failed avatar deletion does not retain signed-out profile");
Directory.Delete(avatarPath);
PrototypeSettings.SaveProfileCache(largeProfile);
Check(PrototypeSettings.GetProfileCache() == largeProfile, "Profile cache recovers after storage is writable again");
PrototypeSettings.ClearProfileCache();

// Failed atomic migration must keep the original settings value until a retry succeeds.
var retryAccount = "retry-addon-account";
var retryPrefix = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
    System.Text.Encoding.UTF8.GetBytes(retryAccount))) + "-";
var retryPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, retryPrefix + "StreamAddons.txt");
localValues[retryPrefix + "StreamAddons"] = legacyUrl;
Directory.CreateDirectory(retryPath + ".tmp");
bool migrationFailed = false;
try { PrototypeSettings.GetStreamAddonText(retryAccount); }
catch (Exception exception) when (PrototypeSettings.IsAccountStorageException(exception)) { migrationFailed = true; }
Check(migrationFailed && (string)localValues[retryPrefix + "StreamAddons"] == legacyUrl,
    "Failed migration retains legacy add-ons");
Directory.Delete(retryPath + ".tmp");
Check(PrototypeSettings.GetStreamAddonText(retryAccount) == legacyUrl, "Legacy migration retries successfully");
File.Delete(retryPath);
Directory.CreateDirectory(retryPath);
PrototypeSettings.ActiveAccountId = retryAccount;
DiagnosticsService.ExpectedWarnings = 1;
Check(!PrototypeSettings.TryGetStreamAddons(out _) && DiagnosticsService.ExpectedWarnings == 0,
    "Display reads report inaccessible add-ons without throwing");
PrototypeSettings.ActiveAccountId = null;
syncClient.RemoteAddons.Add(new StremioAddonDescriptor { Manifest = fixtureManifest, TransportUrl = legacyUrl });
PrototypeSettings.MarkAddonRemoved(legacyUrl, retryAccount);
bool syncFailed = false;
try { await AccountAddonSync.SyncAsync(syncClient, new StremioAddonClient(), retryAccount, "test", default); }
catch (Exception exception) when (PrototypeSettings.IsAccountStorageException(exception)) { syncFailed = true; }
Check(syncFailed && syncClient.RemoteAddons.Count == 1, "Unreadable add-ons prevent remote collection changes");
Directory.Delete(retryPath);
var removalPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, retryPrefix + "RemovedAddonUrls.txt");
File.WriteAllText(removalPath, "{broken");
syncFailed = false;
try { await AccountAddonSync.SyncAsync(syncClient, new StremioAddonClient(), retryAccount, "test", default); }
catch (Exception exception) when (PrototypeSettings.IsAccountStorageException(exception)) { syncFailed = true; }
Check(syncFailed && syncClient.RemoteAddons.Count == 1, "Corrupt removal queue prevents remote collection changes");

var movie = new MetaItem { Id = "movie", Name = "A movie", Poster = "https://example.test/poster.jpg" };
Check(PrototypeSettings.GetWatchHistory().Count == 0, "Empty first-run history");
PrototypeSettings.SaveWatchProgress(movie, movie.Id, 120, 3600);
var saved = PrototypeSettings.GetWatchProgress(movie.Type, movie.Id, movie.Id)!;
Check(saved.PositionSeconds == 120 && saved.Item.Poster == movie.Poster, "Progress and artwork survive serialization");
Check(saved.RemainingText == "58 min left", "Remaining time label");
saved.Item.WatchProgress = saved;
PrototypeSettings.SaveWatchProgress(saved.Item, movie.Id, 180, 3600);
Check(PrototypeSettings.GetWatchHistory().Count == 1, "Updating a title replaces its history without a serialization cycle");
foreach (var position in new[] { 0d, 9d, double.NaN, double.PositiveInfinity })
    PrototypeSettings.SaveWatchProgress(movie, movie.Id, position, 3600);
Check(PrototypeSettings.GetWatchHistory()[0].PositionSeconds == 180, "Invalid and unopened playback preserve saved progress");
PrototypeSettings.SaveWatchProgress(movie, movie.Id, 3420, 3600);
Check(PrototypeSettings.GetWatchHistory().Count == 0, "95 percent completion removes title");
PrototypeSettings.SaveWatchProgress(movie, movie.Id, 100, 3600);
PrototypeSettings.SaveWatchProgress(movie, movie.Id, 0, 3600, completed: true);
Check(PrototypeSettings.GetWatchHistory().Count == 0, "MediaEnded removes progress even if the player resets position");
var series = new MetaItem { Id = "series", Type = "series", Name = "A series" };
PrototypeSettings.SaveWatchProgress(series, "series:1:2", 200, 1200);
Check(PrototypeSettings.GetWatchProgress("series", "series", "series:1:2")?.PositionSeconds == 200, "Resume matches episode identity");
Check(PrototypeSettings.GetWatchProgress("series", "series", "series:1:3") is null, "Another episode starts at zero");
PrototypeSettings.SaveWatchProgress(series, "series:1:3", 300, 1200);
Check(PrototypeSettings.GetWatchHistory().Single().VideoId == "series:1:3", "Shelf keeps the latest episode per series");
for (var index = 0; index < 15; index++)
    PrototypeSettings.SaveWatchProgress(new MetaItem { Id = $"title-{index}" }, $"title-{index}", 120, 1200);
Check(PrototypeSettings.GetWatchHistory().Count == 12, "History is bounded to twelve titles");
var values = ApplicationData.Current.LocalSettings.CreateContainer("WatchHistory", ApplicationDataCreateDisposition.Always).Values;
values["broken"] = "invalid JSON";
values["missing-title"] = "{\"Item\":null,\"PositionSeconds\":120,\"DurationSeconds\":1200}";
Check(PrototypeSettings.GetWatchHistory().Count == 12, "A malformed entry does not hide valid titles");
var guestHistoryIds = PrototypeSettings.GetWatchHistory().Select(item => item.Item.Id).ToHashSet();
PrototypeSettings.ActiveAccountId = "history-account-a";
Check(PrototypeSettings.GetWatchHistory().Select(item => item.Item.Id).ToHashSet().SetEquals(guestHistoryIds) &&
      ApplicationData.Current.LocalSettings.CreateContainer("WatchHistory", ApplicationDataCreateDisposition.Always).Values.Count == 0,
    "Unscoped watch history migrates to the first signed-in account");
var accountATitle = new MetaItem { Id = "account-a-title", Name = "Account A title" };
PrototypeSettings.SaveWatchProgress(accountATitle, accountATitle.Id, 120, 1200);
Check(PrototypeSettings.GetWatchProgress("movie", accountATitle.Id, accountATitle.Id)?.PositionSeconds == 120,
    "Signed-in progress is stored on the active account");
PrototypeSettings.ActiveAccountId = "history-account-b";
Check(PrototypeSettings.GetWatchHistory().Count == 0, "A second account does not see another account's Continue Watching");
var accountBTitle = new MetaItem { Id = "account-b-title", Name = "Account B title" };
PrototypeSettings.SaveWatchProgress(accountBTitle, accountBTitle.Id, 140, 1200);
Check(PrototypeSettings.GetWatchProgress("movie", accountBTitle.Id, accountBTitle.Id)?.PositionSeconds == 140 &&
      PrototypeSettings.GetWatchProgress("movie", accountATitle.Id, accountATitle.Id) is null,
    "Resume positions stay on the account that saved them");
PrototypeSettings.ActiveAccountId = "history-account-a";
Check(PrototypeSettings.GetWatchHistory().Any(item => item.Item.Id == accountATitle.Id) &&
      PrototypeSettings.GetWatchHistory().All(item => item.Item.Id != accountBTitle.Id),
    "Switching back restores the first account's history");
PrototypeSettings.ActiveAccountId = null;
Check(PrototypeSettings.GetWatchHistory().Count == 0, "Guest history stays separate after account migration");
Check(ContinueWatchingIds().Count == 0, "Signed-out Home Continue Watching is empty after account history migration");
PrototypeSettings.ActiveAccountId = "history-account-a";
Check(ContinueWatchingIds().Contains(accountATitle.Id) && !ContinueWatchingIds().Contains(accountBTitle.Id),
    "Signing in reloads Continue Watching from the active account");
PrototypeSettings.ActiveAccountId = "history-account-b";
Check(ContinueWatchingIds().SequenceEqual(new[] { accountBTitle.Id }),
    "Switching accounts reloads Continue Watching for the new account only");
PrototypeSettings.ActiveAccountId = null;
Check(ContinueWatchingIds().Count == 0, "Signing out reloads Continue Watching to the guest shelf");

var mainPageSource = ReadRepoFile("src/StremioXboxPrototype/MainPage.xaml.cs");
Check(MethodBody(mainPageSource, "private void ActivateAccount(").Contains("RefreshContinueWatching();", StringComparison.Ordinal),
    "ActivateAccount refreshes Home Continue Watching when the signed-in account changes");
Check(MethodBody(mainPageSource, "private async void SignOut(").Contains("RefreshContinueWatching();", StringComparison.Ordinal),
    "SignOut refreshes Home Continue Watching before returning to the cached Home panel");
Check(PrototypeSettings.TryGetWatchHistory(out var readableHistory) && readableHistory.Count == 0,
    "Display history reads succeed for a signed-out empty shelf");
ApplicationDataContainer.FailReads = true;
DiagnosticsService.ExpectedWarnings = 1;
Check(!PrototypeSettings.TryGetWatchHistory(out var failedHistory) && failedHistory.Count == 0 &&
      DiagnosticsService.ExpectedWarnings == 0 &&
      DiagnosticsService.LastWarning?.StartsWith("watch-history:") == true,
    "Unreadable watch history is reported without throwing to Home");
ApplicationDataContainer.FailReads = false;
Check(PrototypeSettings.TryGetWatchHistory(out readableHistory) && readableHistory.Count == 0,
    "Display history reads recover after storage is readable again");
foreach (var viewport in new[] { 600d, 960, 1099, 1100, 1280, 1560, 1920, 2560, 3840 })
{
    var columns = TvLayout.GetHomeGridColumnCount(viewport);
    var expectedColumns = viewport >= 1100 ? 5 : 4;
    var cardWidth = TvLayout.GetHomeGridCardWidth(viewport);
    var expectedWidth = Math.Clamp((viewport - 28 * (expectedColumns - 1)) / expectedColumns, 140, 280);
    Check(columns == expectedColumns && Math.Abs(cardWidth - expectedWidth) < 0.001,
        $"Home grid uses {expectedColumns} columns and correctly sized posters at {viewport}px");
}
Check(TvLayout.GetHomeGridColumnCount(double.NaN) == 4 &&
      Math.Abs(TvLayout.GetHomeGridCardWidth(double.NaN) - (960 - 84) / 4d) < 0.001,
    "Home grid uses safe Xbox-sized defaults before layout");
foreach (var (width, height) in new[]
{
    (640d, 360d), (960d, 540d), (1280d, 720d), (1920d, 1080d),
    (2560d, 1440d), (3840d, 2160d), (7680d, 4320d), (2560d, 1080d)
})
{
    var layout = TvLayout.GetViewportLayout(width, height);
    var contentWidth = width - layout.SidebarWidth - layout.ContentGap - layout.HorizontalInset * 2;
    Check(contentWidth > 360 && height - layout.VerticalInset * 2 > 0,
        $"Usable content fits {width} x {height}");
    Check(Math.Abs(layout.HorizontalInset - Math.Clamp(width * 0.035, 18, 56)) < 0.001 &&
        Math.Abs(layout.VerticalInset - Math.Clamp(height * 0.045, 12, 38)) < 0.001,
        $"Controls retain responsive TV-safe spacing at {width} x {height}");
    Check(layout.SidebarWidth == 0 &&
          layout.ContentGap == (width < 900 ? 16 : width < 1400 ? 24 : 32),
        $"Full-width canvas and responsive content gap at {width} x {height}");
}
var referenceLayout = TvLayout.GetViewportLayout(1294, 1024);
var referenceContentWidth = 1294 - referenceLayout.SidebarWidth -
    referenceLayout.ContentGap - referenceLayout.HorizontalInset * 2;
Check(referenceLayout.SidebarWidth == 0 && referenceLayout.ContentGap == 24 &&
      TvLayout.GetHomeGridColumnCount(referenceContentWidth) == 5 &&
      TvLayout.GetHomeGridCardWidth(referenceContentWidth) > 180,
    "1294px reference proportions for the five-column home grid");
var xboxLayout = TvLayout.GetViewportLayout(960, 540);
Check(xboxLayout.StackHeader && !xboxLayout.ShowDetailsPoster,
    "Xbox effective viewport gives header actions and details adequate space");
var desktopLayout = TvLayout.GetViewportLayout(1920, 1080);
Check(!desktopLayout.StackHeader && desktopLayout.ShowDetailsPoster,
    "Wide viewport restores side-by-side layout");
Check(TvLayout.GetViewportLayout(double.NaN, 0) == xboxLayout,
    "Unmeasured viewport uses a safe Xbox-sized fallback");
foreach (var (width, columns, stackTop, stackImport) in new[]
{
    (1090d, 3, false, false), (600d, 3, false, false),
    (430d, 2, false, true), (359d, 1, true, true), (150d, 1, true, true)
})
{
    var grid = TvLayout.GetAddonGridLayout(width);
    Check(grid.Columns == columns && grid.StackTopActions == stackTop &&
          grid.StackImportActions == stackImport && grid.GridWidth <= width &&
          grid.Columns * grid.TileWidth <= grid.GridWidth,
        $"Addon tiles and actions fit {width}px");
}
var libraryPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "library.json");
Check(!File.Exists(libraryPath), "Guest library file is absent before legacy migration");
localValues["Library"] = """[{"id":"legacy-lib","type":"movie","name":"Legacy favorite"}]""";
Check(PrototypeSettings.GetLibrary().Single().Id == "legacy-lib" && File.Exists(libraryPath) &&
      !localValues.ContainsKey("Library"), "Legacy Library setting migrates to library.json");
var savedLibraryJson = File.ReadAllText(libraryPath);
File.Delete(libraryPath);
Directory.CreateDirectory(libraryPath);
var libraryReadFailed = false;
try { PrototypeSettings.ToggleLibrary(new MetaItem { Id = "should-not-write", Name = "Nope", Type = "movie" }); }
catch (Exception exception) when (PrototypeSettings.IsAccountStorageException(exception)) { libraryReadFailed = true; }
Check(libraryReadFailed && Directory.Exists(libraryPath), "Failed library read does not overwrite saved favorites");
Directory.Delete(libraryPath);
File.WriteAllText(libraryPath, "{broken");
libraryReadFailed = false;
try { PrototypeSettings.GetLibrary(); }
catch (Exception exception) when (PrototypeSettings.IsAccountStorageException(exception)) { libraryReadFailed = true; }
Check(libraryReadFailed && File.ReadAllText(libraryPath) == "{broken", "Corrupt library is not treated as empty");
libraryReadFailed = false;
try { PrototypeSettings.ToggleLibrary(new MetaItem { Id = "should-not-write", Name = "Nope", Type = "movie" }); }
catch (Exception exception) when (PrototypeSettings.IsAccountStorageException(exception)) { libraryReadFailed = true; }
Check(libraryReadFailed && File.ReadAllText(libraryPath) == "{broken", "A failed toggle does not replace a corrupt library");
File.WriteAllText(libraryPath, savedLibraryJson);
Check(PrototypeSettings.IsInLibrary("legacy-lib"), "Library recovers after storage is readable again");

var guestFavorite = new MetaItem { Id = "tt-guest-test", Name = "Guest favorite", Type = "movie" };
PrototypeSettings.ToggleLibrary(guestFavorite);
Check(PrototypeSettings.IsInLibrary(guestFavorite.Id), "Guest favorites are stored locally");

var client = new StremioAccountClient();
var favorite = new MetaItem { Id = "tt-account-test", Name = "Account favorite", Type = "movie" };
client.Remote.Add(new StremioLibraryItem { Id = favorite.Id, Name = favorite.Name, Type = favorite.Type });
PrototypeSettings.ActiveAccountId = "account-a";
await AccountLibrarySync.SyncAsync(client, "account-a", "test");
Check(PrototypeSettings.IsInLibrary(favorite.Id), "Remote favorites populate the account cache");
Check(!PrototypeSettings.IsInLibrary(guestFavorite.Id) && client.Remote.All(item => item.Id != guestFavorite.Id),
    "Unscoped favorites remain available as a guest and aren't uploaded to the account");
PrototypeSettings.SetStreamAddonText("https://account-a.example/manifest.json");
PrototypeSettings.MarkAddonRemoved("https://removed.example/manifest.json");
PrototypeSettings.ToggleLibrary(favorite);
client.BeforePut = () => throw new IOException("Simulated network failure");
try
{
    await AccountLibrarySync.SyncAsync(client, "account-a", "test");
    throw new Exception("The simulated failure should propagate");
}
catch (IOException) { }
Check(!PrototypeSettings.IsInLibrary(favorite.Id) && PrototypeSettings.ReadAccountLibrary("account-a").Pending.Count == 1,
    "A failed upload keeps the deletion queued");

PrototypeSettings.ActiveAccountId = "account-b";
Check(PrototypeSettings.GetLibrary().Count == 0 && PrototypeSettings.GetStreamAddons().Count == 0 &&
      PrototypeSettings.GetRemovedAddonUrls().Count == 0, "Accounts have separate caches and pending changes");
PrototypeSettings.ActiveAccountId = "account-a";
client.BeforePut = null;
await AccountLibrarySync.SyncAsync(client, "account-a", "test");
Check(!PrototypeSettings.IsInLibrary(favorite.Id) && client.Remote.Single().Removed,
    "An acknowledged deletion stays deleted locally and remotely");

PrototypeSettings.ToggleLibrary(favorite);
client.BeforePut = () => PrototypeSettings.ToggleLibrary(favorite);
await AccountLibrarySync.SyncAsync(client, "account-a", "test");
Check(!PrototypeSettings.IsInLibrary(favorite.Id) && !client.Remote.Single().Removed &&
      PrototypeSettings.ReadAccountLibrary("account-a").Pending.Count == 1,
    "An explicit re-add uploads, and an edit made during upload remains pending");
client.BeforePut = null;
await AccountLibrarySync.SyncAsync(client, "account-a", "test");
Check(!PrototypeSettings.IsInLibrary(favorite.Id) && client.Remote.Single().Removed,
    "The next sync uploads the edit made during the prior request");

PrototypeSettings.ToggleLibrary(favorite);
await AccountLibrarySync.SyncAsync(client, "account-a", "test");
client.Remote.Single().Removed = true;
await AccountLibrarySync.SyncAsync(client, "account-a", "test");
Check(!PrototypeSettings.IsInLibrary(favorite.Id) && client.Remote.Single().Removed,
    "A remote deletion supersedes a cached favorite");

var pool = Enumerable.Range(0, 50).ToArray();
var monday = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(13));
var sunday = new DateTimeOffset(2026, 12, 20, 22, 0, 0, TimeSpan.FromHours(13));
var nextMonday = monday.AddDays(7);
var thisWeek = WeeklyRotation.Shuffle(pool, monday, "home-movie");
Check(thisWeek.SequenceEqual(WeeklyRotation.Shuffle(pool, sunday, "home-movie")), "Weekly rotation is stable within a week");
Check(thisWeek.OrderBy(x => x).SequenceEqual(pool), "Weekly rotation keeps every title");
Check(!thisWeek.Take(8).SequenceEqual(WeeklyRotation.Shuffle(pool, nextMonday, "home-movie").Take(8)), "Weekly rotation changes the next week");
Check(!thisWeek.Take(8).SequenceEqual(WeeklyRotation.Shuffle(pool, monday, "home-series").Take(8)), "Movie and series rotations differ");
Check(!thisWeek.Take(8).SequenceEqual(pool.Take(8)), "Weekly rotation does not keep catalog order");

MetaItem Meta(int n) => new() { Id = "tt" + n, Type = "movie", Name = "Title " + n };
IReadOnlyList<MetaItem> PageOf(int skip) => Enumerable.Range(skip, CatalogPool.PageSize).Select(Meta).ToList();
var requestedSkips = new List<int>();
var pooled = await CatalogPool.LoadAsync((skip, _) =>
{
    lock (requestedSkips) requestedSkips.Add(skip);
    return Task.FromResult(PageOf(skip));
});
Check(requestedSkips.OrderBy(x => x).SequenceEqual(new[] { 0, 50, 100 }) && pooled.Count == 150 &&
      pooled[0].Id == "tt0" && pooled[149].Id == "tt149", "Catalog pool loads three pages in order");
var overlapping = CatalogPool.Merge(new[] { PageOf(0), (IReadOnlyList<MetaItem>)Enumerable.Range(45, 50).Select(Meta).ToList() });
Check(overlapping.Count == 95 && overlapping.Select(m => m.Id).Distinct().Count() == 95,
    "Catalog pool drops titles that shift between pages");
var partial = await CatalogPool.LoadAsync((skip, _) => skip == 100
    ? Task.FromException<IReadOnlyList<MetaItem>>(new HttpRequestException("page 3 down"))
    : Task.FromResult(PageOf(skip)));
Check(partial.Count == 100, "A failed extra page keeps the titles that did load");
var firstPageFailed = false;
try
{
    await CatalogPool.LoadAsync((skip, _) => skip == 0
        ? Task.FromException<IReadOnlyList<MetaItem>>(new HttpRequestException("catalog down"))
        : Task.FromResult(PageOf(skip)));
}
catch (HttpRequestException) { firstPageFailed = true; }
Check(firstPageFailed, "First-page failure still reports the catalog as unavailable");
Check(WeeklyRotation.Shuffle(pooled, monday, "home-movie").Take(16).Count(m => int.Parse(m.Id[2..]) >= 50) > 0,
    "Weekly rotation draws from the wider pool, not just the first page");

string MetaKey(MetaItem m) => m.Type + ":" + m.Id;
var byIdentity = WeeklyRotation.Shuffle(pooled, monday, "home-movie", MetaKey);
var reordered = pooled.Reverse().ToList();
Check(byIdentity.Take(16).Select(MetaKey).SequenceEqual(WeeklyRotation.Shuffle(reordered, sunday, "home-movie", MetaKey).Take(16).Select(MetaKey)),
    "Identity rotation keeps the same shelves when the catalog order shifts mid-week");
Check(!byIdentity.Take(16).Select(MetaKey).SequenceEqual(WeeklyRotation.Shuffle(pooled, nextMonday, "home-movie", MetaKey).Take(16).Select(MetaKey)),
    "Identity rotation still changes the next week");
Check(byIdentity.Count == pooled.Count && byIdentity.Select(MetaKey).Distinct().Count() == pooled.Count,
    "Identity rotation keeps every title exactly once");

CatalogCache.Folder = Directory.CreateTempSubdirectory("catalog-cache-tests-").FullName;
var nowUtc = DateTimeOffset.UtcNow;
Check(await CatalogCache.ReadAsync("movie", nowUtc) is null, "Missing catalog cache reads as empty");
var withVideos = PageOf(0).Select(m => { m.Videos.Add(new VideoItem { Id = m.Id + ":1:1" }); m.Cast.Add("Actor"); return m; }).ToList();
await CatalogCache.WriteAsync("movie", withVideos);
var restoredCatalog = await CatalogCache.ReadAsync("movie", nowUtc);
Check(restoredCatalog is { Count: 50 } && restoredCatalog.Select(MetaKey).SequenceEqual(withVideos.Select(MetaKey)) &&
      restoredCatalog.All(m => m.Videos.Count == 0 && m.Cast.Count == 0),
    "Catalog cache round-trips card fields and drops heavy metadata");
File.SetLastWriteTimeUtc(Path.Combine(CatalogCache.Folder, "home-catalog-movie.json"), (nowUtc - TimeSpan.FromDays(15)).UtcDateTime);
Check(await CatalogCache.ReadAsync("movie", nowUtc) is null, "Catalog cache older than two weeks is ignored");
File.WriteAllText(Path.Combine(CatalogCache.Folder, "home-catalog-series.json"), "{not json");
DiagnosticsService.ExpectedWarnings = 1;
Check(await CatalogCache.ReadAsync("series", nowUtc) is null && DiagnosticsService.ExpectedWarnings == 0 &&
      DiagnosticsService.LastWarning?.StartsWith("catalog-cache:") == true,
    "Corrupt catalog cache is ignored and logged, not thrown");

Check(PosterDecode.Width(152, 1.0) == 200 && PosterDecode.Width(152, 1.5) == 280,
    "Poster decode size follows the drawn size, focus zoom and display scale");
Check(PosterDecode.Width(400, 2.0) == PosterDecode.Maximum && PosterDecode.Width(50, 1.0) == PosterDecode.Minimum &&
      PosterDecode.Width(double.NaN, 1.0) == PosterDecode.Maximum,
    "Poster decode size is clamped and safe before layout");

Console.WriteLine($"All {checks} stream, watch-history, TV-layout, catalog-rotation, and account-sync checks passed.");

void Check(bool condition, string label)
{
    if (!condition) throw new Exception(label);
    checks++;
}

IReadOnlyList<string> ContinueWatchingIds() =>
    PrototypeSettings.GetWatchHistory().Select(progress => progress.Item.Id).ToList();

string ReadRepoFile(string relativePath)
{
    foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
    }
    throw new FileNotFoundException("Could not find " + relativePath);
}

string MethodBody(string source, string signature)
{
    var start = source.IndexOf(signature, StringComparison.Ordinal);
    if (start < 0) throw new Exception("Missing method " + signature);
    var brace = source.IndexOf('{', start);
    if (brace < 0) throw new Exception("Missing body for " + signature);
    var depth = 0;
    for (var index = brace; index < source.Length; index++)
    {
        if (source[index] == '{') depth++;
        else if (source[index] == '}' && --depth == 0)
            return source[brace..(index + 1)];
    }
    throw new Exception("Unbalanced body for " + signature);
}
