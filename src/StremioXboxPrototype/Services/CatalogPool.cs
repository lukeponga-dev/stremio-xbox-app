using StremioXboxPrototype.Models;

namespace StremioXboxPrototype.Services;

/// <summary>
/// Builds a wider popular pool from several catalog pages so the weekly Home
/// rotation has more titles to choose from and repeats less often.
/// </summary>
public static class CatalogPool
{
    // Cinemeta's "top" catalog returns 50 titles per page (verified 2026-12-20).
    public const int PageSize = 50;
    public const int DefaultPages = 3;

    public delegate Task<IReadOnlyList<MetaItem>> PageLoader(int skip, CancellationToken cancellationToken);

    /// <summary>
    /// Loads <paramref name="pages"/> pages in parallel. The first page is required and its
    /// failure is thrown; later pages are best-effort so one slow page never empties Home.
    /// </summary>
    public static async Task<IReadOnlyList<MetaItem>> LoadAsync(
        PageLoader loadPage, int pages = DefaultPages, CancellationToken cancellationToken = default)
    {
        pages = Math.Max(1, pages);
        var first = loadPage(0, cancellationToken);
        var extra = Enumerable.Range(1, pages - 1)
            .Select(page => TryLoadAsync(loadPage, page * PageSize, cancellationToken))
            .ToList();

        var results = new List<IReadOnlyList<MetaItem>> { await first };
        foreach (var page in extra) results.Add(await page);
        cancellationToken.ThrowIfCancellationRequested();
        return Merge(results);
    }

    /// <summary>Concatenates pages in order, dropping duplicates that shift between pages.</summary>
    public static IReadOnlyList<MetaItem> Merge(IEnumerable<IReadOnlyList<MetaItem>> pages)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var merged = new List<MetaItem>();
        foreach (var page in pages)
            foreach (var item in page)
                if (!string.IsNullOrWhiteSpace(item.Id) && seen.Add(item.Type + ":" + item.Id))
                    merged.Add(item);
        return merged;
    }

    private static async Task<IReadOnlyList<MetaItem>> TryLoadAsync(
        PageLoader loadPage, int skip, CancellationToken cancellationToken)
    {
        try
        {
            return await loadPage(skip, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return Array.Empty<MetaItem>();
        }
    }
}
