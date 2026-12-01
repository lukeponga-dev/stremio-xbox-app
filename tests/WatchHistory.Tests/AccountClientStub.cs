using StremioXboxPrototype.Models;

namespace StremioXboxPrototype.Services;

internal sealed class StremioAccountClient
{
    public List<StremioLibraryItem> Remote { get; } = new();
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
}
