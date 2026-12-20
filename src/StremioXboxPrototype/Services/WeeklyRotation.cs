using System.Globalization;

namespace StremioXboxPrototype.Services;

/// <summary>
/// Reorders catalog results so Home shows a different selection each ISO week.
/// The order is deterministic for a given week and key, so refreshes and restarts
/// within the same week keep the same titles instead of reshuffling.
/// </summary>
public static class WeeklyRotation
{
    public static IReadOnlyList<T> Shuffle<T>(IReadOnlyList<T> items, DateTimeOffset now, string key)
    {
        if (items.Count < 2) return items;

        var result = items.ToArray();
        var state = Seed(now, key);
        // Fisher-Yates with a fixed PRNG; System.Random's seeded sequence is not a stable contract.
        for (var i = result.Length - 1; i > 0; i--)
        {
            var j = (int)(Next(ref state) % (ulong)(i + 1));
            (result[i], result[j]) = (result[j], result[i]);
        }
        return result;
    }

    /// <summary>
    /// Orders by a weekly hash of each item's identity rather than its position, so the
    /// same titles stay on top even if the source catalog's order shifts mid-week. That
    /// keeps a cached Home and a freshly downloaded Home showing the same shelves.
    /// </summary>
    public static IReadOnlyList<T> Shuffle<T>(IReadOnlyList<T> items, DateTimeOffset now, string key, Func<T, string> identity)
    {
        if (items.Count < 2) return items;
        var seed = Seed(now, key);
        return items
            .Select((item, index) => (Item: item, Rank: Mix(seed ^ Hash(identity(item))), Index: index))
            .OrderBy(entry => entry.Rank)
            .ThenBy(entry => entry.Index)
            .Select(entry => entry.Item)
            .ToArray();
    }

    private static ulong Hash(string value)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in value)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    private static ulong Mix(ulong value)
    {
        var state = value;
        return Next(ref state);
    }

    public static ulong Seed(DateTimeOffset now, string key)
    {
        var date = now.Date;
        var week = (ulong)(ISOWeek.GetYear(date) * 100 + ISOWeek.GetWeekOfYear(date));
        // FNV-1a over the key keeps movie and series rotations independent.
        var hash = 14695981039346656037UL;
        foreach (var c in key)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }
        return hash ^ (week * 0x9E3779B97F4A7C15UL);
    }

    // SplitMix64.
    private static ulong Next(ref ulong state)
    {
        var z = state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
