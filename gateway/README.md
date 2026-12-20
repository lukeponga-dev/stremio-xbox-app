# Kiwi Cloud Signed Playback Gateway

> **Not used by the app.** The beta access code field and the app-side `SignedPlaybackClient` were removed on 2026-12-20, and so was `tests/SignedPlayback.Tests`. The app now connects only to ordinary Stremio streaming servers. This gateway is kept for reference; the app steps below no longer apply.

A zero-dependency Node.js (v20+) signed playback gateway matching the `SignedPlaybackClient` contract in `src/StremioXboxPrototype/Services/SignedPlaybackClient.cs`.

## Endpoints

| Route | Auth | Purpose |
| --- | --- | --- |
| `GET /healthz` | Public | Liveness check (`200 OK`, `{"status":"ok"}`). Does not expose upstream or tester details. |
| `GET /v1/status` | `Bearer <access_code>` | Verifies tester access (`204 No Content` on success, `401` otherwise). |
| `POST /v1/playback-sessions` | `Bearer <access_code>` | Accepts `{"info_hash":"<40 or 64 hex>","file_index":<int>}`, enforces the allowlist, and returns `{"playback_path":"media/<id>?ticket=<signed_token>"}`. |
| `GET` / `HEAD` `/media/<id>?ticket=<token>` | Signed ticket | Validates signature, expiry, path binding, and non-revocation, then streams byte ranges from the private Stremio upstream. |

### Security properties

- Tester credentials are stored only as SHA-256 digests and checked with `crypto.timingSafeEqual`.
- Short-lived playback tickets are HMAC-SHA256 signed, bound to `(tester, media/<id>, expires, nonce, tester_sha256)`, and never contain the raw tester credential.
- Revoking a tester in `config.local.json` blocks both new sessions (`401`) and previously issued tickets (`403`) immediately without restarting.
- Upstream URL, torrent hash, and file index are resolved strictly server-side from the allowlist; callers cannot supply upstream origins, paths, or tracker URLs.
- Upstream requests forward only a validated `Range` header and `Accept-Encoding: identity` (never `Authorization`, `Cookie`, or proxy headers).
- All responses include `Cache-Control: private, no-store`, `Referrer-Policy: no-referrer`, and `X-Content-Type-Options: nosniff`. Logs never print `Authorization` headers or `?ticket=` query values.

## Quick start (local)

1. Initialize your git-ignored local config and add a tester:

```bash
cd gateway
node manage.mjs init
node manage.mjs add-tester local-tester
```

Save the printed access code — only its SHA-256 hash is stored in `gateway/config.local.json`.

2. Start the gateway:

```bash
npm start
```

By default it listens on `http://127.0.0.1:18470/` and proxies allowlisted media to `http://127.0.0.1:11470` (your private local Stremio server). The default allowlist includes the openly licensed Big Buck Bunny CC BY 3.0 sample (`dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c`, index `1`, `id: "demo"`).

### CLI options

```bash
node gateway/server.mjs \
  --host 127.0.0.1 \
  --port 18470 \
  --upstream https://stremio-server.tail2b8f8b.ts.net \
  --ticket-ttl 1800
```

- `--allow-all`: allows any valid `info_hash` / `file_index` for local development (strict allowlist by default).
- `--tls-cert <pem> --tls-key <pem>`: serves HTTPS directly (required by `SignedPlaybackClient` in the Windows/Xbox app unless fronted by Caddy/Tailscale HTTPS).
- `--max-range-bytes <n>`: caps maximum bytes per `Range` request (`0` = unlimited for full playback).

### Managing testers & media

```bash
node gateway/manage.mjs list-testers
node gateway/manage.mjs add-tester beta-2
node gateway/manage.mjs revoke-tester beta-2
node gateway/manage.mjs allow-media movie1 <40-char-info-hash> 0
node gateway/manage.mjs list-media
```

Changes to `gateway/config.local.json` reload automatically while the server is running.

## Quick verification with `curl`

```bash
# 1. Public health check
curl -i http://127.0.0.1:18470/healthz

# 2. Authenticated status check (expect HTTP 204)
curl -i -H "Authorization: Bearer $CODE" http://127.0.0.1:18470/v1/status

# 3. Prepare a signed playback link for the Big Buck Bunny sample
PLAYBACK_PATH=$(curl -s -X POST \
  -H "Authorization: Bearer $CODE" \
  -H "Content-Type: application/json" \
  -d '{"info_hash":"dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c","file_index":1}' \
  http://127.0.0.1:18470/v1/playback-sessions | node -e "console.log(JSON.parse(require('fs').readFileSync(0,'utf8')).playback_path)")

# 4. Probe byte range (expect HTTP 206 Partial Content)
curl -i -H "Range: bytes=0-1023" "http://127.0.0.1:18470/$PLAYBACK_PATH" -o /dev/null
```

## Connecting from the Windows / Xbox UWP app

`SignedPlaybackClient` requires `https://`. To test from Windows or Xbox:

1. Put Caddy (or Tailscale Serve / TLS certs via `--tls-cert` and `--tls-key`) in front of the gateway so the endpoint uses a trusted HTTPS certificate.
2. In the app under **Developer / Advanced → Server**, enter the gateway's `https://` URL and paste the tester access code into **Beta access code (optional)**.
3. Do not expose the raw Stremio port publicly.

## Running tests

```bash
npm test
```

To also verify against the real C# `SignedPlaybackClient`:

```bash
GATEWAY_URL=http://127.0.0.1:18470/ \
GATEWAY_CODE=<your_access_code> \
GATEWAY_HASH=dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c \
GATEWAY_FILE_INDEX=1 \
dotnet run --project ../tests/SignedPlayback.Tests -- fixture
```

## Docker deployment

```bash
docker compose up --build -d
```

Ensure `gateway/config.local.json` exists first and keep port `18470` bound to loopback behind Caddy or a private Tailscale network.
