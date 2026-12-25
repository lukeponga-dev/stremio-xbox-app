using StremioXboxPrototype.Models;

namespace StremioXboxPrototype.Services;

internal sealed class StremioAccountClient
{
    public List<StremioLibraryItem> Remote { get; } = new();
    public List<StremioAddonDescriptor> RemoteAddons { get; } = new();
    public Action? BeforePut { get; set; }

    public Task<IReadOnlyList<StremioLibraryItem>> GetLibraryAsync(string authKey, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<StremioLibraryItem>>(Remote.ToList());

    public Task PutLibraryChangesAsync(string authKey, IReadOnlyList<StremioLibraryItem> changes,
        CancellationToken cancellationToken)
    {
        BeforePut?.Invoke();
        foreach (var change in changes)
        {
            Remote.RemoveAll(item => item.Id == change.Id);
            Remote.Add(change);
        }
        return Task.CompletedTask;
    }

    // Exercise the real account add-on sync without contacting external providers.
    public Task<IReadOnlyList<StremioAddonDescriptor>> GetAddonCollectionAsync(string authKey, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<StremioAddonDescriptor>>(RemoteAddons.ToList());

    public Task SetAddonCollectionAsync(string authKey, IReadOnlyList<StremioAddonDescriptor> addons, CancellationToken token)
    {
        RemoteAddons.Clear();
        RemoteAddons.AddRange(addons);
        return Task.CompletedTask;
    }
}

internal sealed class StremioAddonClient
{
    public Task<AddonManifest> GetManifestAsync(Uri uri, CancellationToken token) =>
        throw new InvalidOperationException("The test fixture must supply a manifest.");
}
