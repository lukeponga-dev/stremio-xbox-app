using Windows.Security.Credentials;
using Windows.Storage;

namespace StremioXboxPrototype.Services;

internal static class SignedPlaybackAccess
{
    private const string Resource = "KiwiCloud.SignedPlayback.Beta";
    private const string ServerKey = "SignedPlaybackBetaServer";
    private static string Key(Uri uri) => uri.AbsoluteUri.TrimEnd('/');
    private static string? Saved => ApplicationData.Current.LocalSettings.Values[ServerKey] as string;
    internal static bool IsEnabledFor(Uri uri) => string.Equals(Saved, Key(uri), StringComparison.Ordinal);

    internal static string Get(Uri uri)
    {
        try
        {
            var item = new PasswordVault().Retrieve(Resource, Key(uri));
            item.RetrievePassword();
            return item.Password;
        }
        catch (Exception)
        {
            throw new InvalidOperationException("Beta access code unavailable. Enter it again or disconnect the server.");
        }
    }

    internal static void Save(Uri uri, string code)
    {
        var previous = Saved;
        var key = Key(uri);
        var vault = new PasswordVault();
        vault.Add(new PasswordCredential(Resource, key, code));
        ApplicationData.Current.LocalSettings.Values[ServerKey] = key;
        if (previous is not null && previous != key) Remove(previous);
    }

    internal static void Clear()
    {
        var previous = Saved;
        ApplicationData.Current.LocalSettings.Values.Remove(ServerKey);
        if (previous is not null) Remove(previous);
    }

    private static void Remove(string key)
    {
        var vault = new PasswordVault();
        try { vault.Remove(vault.Retrieve(Resource, key)); } catch { }
    }
}