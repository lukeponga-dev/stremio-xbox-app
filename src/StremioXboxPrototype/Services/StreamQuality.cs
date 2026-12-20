using System.Text.RegularExpressions;
using StremioXboxPrototype.Models;

namespace StremioXboxPrototype.Services;

/// <summary>Reads a coarse video-quality rank from add-on display text.</summary>
public static class StreamQuality
{
    public const int Unknown = 0;
    public const int Low = -1;

    private static readonly Regex Cam = new(@"\b(cam|camrip|hdcam|ts|telesync|hdts|tc|telecine)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Uhd = new(@"\b(2160p|4k|uhd)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex FullHd = new(@"\b1080[pi]\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Hd = new(@"\b720p\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Sd = new(@"\b(480p|576p|360p|sd|dvdrip)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>4 = 2160p, 3 = 1080p, 2 = 720p, 1 = SD, 0 = unknown, -1 = cam/telesync.</summary>
    public static int Rank(StreamItem stream) =>
        Rank(string.Join(" ", stream.Name, stream.Title, stream.Description, stream.BehaviorHints?.Filename));

    public static int Rank(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Unknown;
        try
        {
            // Camera releases are poor regardless of the advertised resolution.
            if (Cam.IsMatch(text)) return Low;
            if (Uhd.IsMatch(text)) return 4;
            if (FullHd.IsMatch(text)) return 3;
            if (Hd.IsMatch(text)) return 2;
            if (Sd.IsMatch(text)) return 1;
        }
        catch (RegexMatchTimeoutException) { }
        return Unknown;
    }

    public static string? Label(int rank) => rank switch
    {
        4 => "4K",
        3 => "1080p",
        2 => "720p",
        1 => "SD",
        _ => null
    };
}
