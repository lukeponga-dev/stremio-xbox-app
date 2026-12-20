using Windows.Security.Credentials;
using Windows.Storage;

namespace StremioXboxPrototype.Services;

/// <summary>
/// Removes the beta access code that earlier builds stored, so it doesn't stay on the console
/// after the feature was removed. Safe to call on every launch.
/// </summary>
internal static class LegacyBetaAccess
{
    private const string Resource = "KiwiCloud.SignedPlayback.Beta";
    private const string ServerKey = "SignedPlaybackBetaServer";

    internal static void Forget()
    {
        var settings = ApplicationData.Current.LocalSettings.Values;
        if (!settings.ContainsKey(ServerKey)) return;
        settings.Remove(ServerKey);
        try
        {
            var vault = new PasswordVault();
            foreach (var credential in vault.FindAllByResource(Resource)) vault.Remove(credential);
        }
        catch (Exception)
        {
            // FindAllByResource throws when nothing is stored; there is nothing left to remove.
        }
    }
}
