using System.Net;
using StremioXboxPrototype.Services;

var server = new Uri("https://example.test/beta/");
var code = new string('a', 32);
if (args is ["fixture"])
{
    var local = new Uri(Environment.GetEnvironmentVariable("KIWI_FIXTURE_URL")!);
    if (!local.IsLoopback || local.Scheme != "http") throw new Exception("Fixture must be loopback HTTP");
    var invite = Environment.GetEnvironmentVariable("KIWI_FIXTURE_CODE")!;
    using var wire = new HttpClient(new FixtureTransport(local));
    var gateway = new SignedPlaybackClient(wire);
    var host = new Uri("https://fixture.invalid/");
    await gateway.ConnectAsync(host, invite, default);
    var hash = Environment.GetEnvironmentVariable("KIWI_FIXTURE_HASH") ?? new string('a', 40);
    var fileIndex = int.Parse(Environment.GetEnvironmentVariable("KIWI_FIXTURE_FILE_INDEX") ?? "0");
    var signed = await gateway.PrepareAsync(host, invite, hash, fileIndex, default);
    if (signed.Host != host.Host || signed.Query.Contains(invite)) throw new Exception("Unexpected media address");
    foreach (var offset in new[] { 100, 20 })
    {
        using var seek = new HttpRequestMessage(HttpMethod.Get, signed);
        seek.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, offset+9);
        using var result = await wire.SendAsync(seek);
        if (result.StatusCode != HttpStatusCode.PartialContent ||
            result.Content.Headers.ContentRange?.From != offset ||
            (await result.Content.ReadAsByteArrayAsync()).Length != 10) throw new Exception("Range failed");
    }
    Console.WriteLine("Real C# client and loopback gateway passed connection, signed prepare, and seek-range checks.");
    return;
}

var fake = new Stub();
using var http = new HttpClient(fake);
var client = new SignedPlaybackClient(http);
await client.ConnectAsync(server, code, default);
if (fake.Uri?.AbsolutePath != "/beta/v1/status" || fake.Auth != $"Bearer {code}") throw new Exception("Status request");
var uri = await client.PrepareAsync(server, code, new string('a', 40), 2, default);
if (fake.Uri?.AbsolutePath != "/beta/v1/playback-sessions" || fake.Body?.Contains("\"file_index\":2") != true
    || uri.AbsolutePath != "/beta/media/demo" || uri.Query.Contains(code)) throw new Exception("Prepare request");
foreach (var path in new[] { "https://elsewhere.test/media/demo?ticket=abc", "//elsewhere.test/media/demo?ticket=abc",
    "media/../admin?ticket=abc", "media/%2fadmin?ticket=abc", "media/demo?ticket=abc&extra=1", "media/demo?ticket=" })
    if (SignedPlaybackClient.TryPlaybackPath(server, path, out _)) throw new Exception("Accepted invalid ticket path");
if (SignedPlaybackClient.AcceptsServer(new Uri("http://example.test/"))) throw new Exception("Accepted HTTP");
try { await client.ConnectAsync(server, "bad credential", default); throw new Exception("Accepted bad credential"); }
catch (InvalidDataException) { }
fake.Status = HttpStatusCode.Redirect;
try { await client.ConnectAsync(server, code, default); throw new Exception("Accepted redirect response"); }
catch (HttpRequestException e) when (e.Message.Contains("302") && !e.Message.Contains(code)) { }
Console.WriteLine("Signed playback client checks passed.");

sealed class Stub : HttpMessageHandler
{
    public Uri? Uri;
    public string? Auth;
    public string? Body;
    public HttpStatusCode Status = HttpStatusCode.OK;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Uri = request.RequestUri;
        Auth = request.Headers.Authorization?.ToString();
        Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        return new HttpResponseMessage(Status) { Content = new StringContent("{\"playback_path\":\"media/demo?ticket=abc.def\"}") };
    }
}


sealed class FixtureTransport(Uri fixture) : HttpClientHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri?.Host != "fixture.invalid") throw new Exception("Not a test-only request");
        request.RequestUri = new Uri(fixture, request.RequestUri.PathAndQuery);
        return base.SendAsync(request, ct);
    }
}