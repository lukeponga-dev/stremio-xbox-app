using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace StremioXboxPrototype.Services;

internal sealed class SignedPlaybackClient(HttpClient http)
{
    internal static bool AcceptsServer(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 &&
        uri.Query.Length == 0 && uri.Fragment.Length == 0;

    internal Task ConnectAsync(Uri server, string credential, CancellationToken ct) =>
        SendStatusAsync(server, credential, ct);

    private async Task SendStatusAsync(Uri server, string credential, CancellationToken ct)
    {
        using var response = await SendAsync(server, credential, "v1/status", HttpMethod.Get, null, ct);
    }

    internal async Task<Uri> PrepareAsync(Uri server, string credential, string hash, int index, CancellationToken ct)
    {
        if ((hash.Length != 40 && hash.Length != 64) || !hash.All(Uri.IsHexDigit) || index < -1)
            throw new InvalidDataException("Invalid torrent selection.");
        var payload = FormattableString.Invariant($"{{\"info_hash\":\"{hash}\",\"file_index\":{index}}}");
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await SendAsync(server, credential, "v1/playback-sessions", HttpMethod.Post, content, ct);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("playback_path", out var item) || item.ValueKind != JsonValueKind.String ||
            !TryPlaybackPath(server, item.GetString(), out var result))
            throw new InvalidDataException("The beta gateway returned an invalid playback link.");
        return result!;
    }

    private static Uri Root(Uri server) => new(server.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");

    internal static bool TryPlaybackPath(Uri server, string? path, out Uri? result)
    {
        result = null;
        if (!AcceptsServer(server) || path is null || path.Length > 1024 || path.Contains('\\') ||
            path.Contains('#') || !path.StartsWith("media/", StringComparison.Ordinal))
            return false;
        var parts = path.Split('?', 2);
        var id = parts[0].AsSpan("media/".Length);
        if (id.IsEmpty || !id.ToString().All(IsTokenCharacter) || parts.Length != 2 ||
            !parts[1].StartsWith("ticket=", StringComparison.Ordinal))
            return false;
        var ticket = parts[1]["ticket=".Length..];
        if (ticket.Length == 0 || !ticket.All(c => IsTokenCharacter(c) || c == '.')) return false;
        result = new Uri(Root(server), path);
        return true;
    }

    private static bool IsTokenCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_';

    private async Task<HttpResponseMessage> SendAsync(Uri server, string credential, string route,
        HttpMethod method, HttpContent? content, CancellationToken ct)
    {
        if (!AcceptsServer(server)) throw new InvalidDataException("Tester access requires HTTPS.");
        if (credential.Length is < 16 or > 200 || !credential.All(IsTokenCharacter))
            throw new InvalidDataException("Enter a valid beta access code.");
        using var request = new HttpRequestMessage(method, new Uri(Root(server), route)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, ct); }
        catch (HttpRequestException) { throw new HttpRequestException("Could not reach the beta gateway."); }
        if (response.IsSuccessStatusCode) return response;
        var status = (int)response.StatusCode;
        response.Dispose();
        throw new HttpRequestException($"Beta gateway returned HTTP {status}.");
    }
}
