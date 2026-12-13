# Signed playback beta, development only

- In Playback server settings, use a trusted HTTPS gateway URL. The optional Beta access code belongs in the masked field, never in the URL. Successful verification saves it in Windows Credential Locker. Disconnect removes it. Leave it blank for an ordinary server; a previously saved beta code is reused for that same URL.
- GET v1/status confirms bearer access. POST v1/playback-sessions accepts an info_hash and file_index, with no caller-supplied upstream or tracker URLs. The client accepts only a same-server relative media path carrying a playback ticket. It does not cache signed playback URLs.
- The gateway fixture uses synthetic bytes and an intentionally fake hash. It is not a Stremio relay and is not deployed. No credentials are committed. Do not expose the raw Stremio port.
- Windows checks: dotnet run --project tests/SignedPlayback.Tests and python tests/SignedPlayback.Tests/gateway_fixture.py.
- Before testing on Xbox: connect the signed gateway privately to a single authorized Stremio sample, use separate tester credentials, enforce upstream allowlisting and limits, and capture playback start, forward/back seek, cancel, expiry/retry, and revocation. Ticket renewal during playback is not implemented. Do not use the Store upload artifact as a sideload package.

Run python tests/SignedPlayback.Tests/run_integration.py to exercise the actual C# client through the loopback fixture, including forward and backward byte ranges.

## Private Stremio sample
Run python -B tests/SignedPlayback.Tests/stremio_sample_smoke.py for the byte-range gateway checks, and python -B tests/SignedPlayback.Tests/run_stremio_integration.py for the C# client against the same private upstream. Both bind the test gateway only to loopback and accept only Big Buck Bunny, (c) 2008 Blender Foundation, CC BY 3.0 (https://peach.blender.org/about/). Metadata: https://webtorrent.io/torrents/big-buck-bunny.torrent. These are small bounded byte reads, not a player or public serving configuration. The signed sideload copy is not the Store upload; device trust and installation are not verified.
