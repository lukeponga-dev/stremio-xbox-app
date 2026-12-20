import assert from "node:assert/strict";
import fs from "node:fs";
import http from "node:http";
import os from "node:os";
import path from "node:path";
import test from "node:test";
import {
  createGateway,
  generateAccessCode,
  hashCredential,
  parseRangeHeader,
} from "./server.mjs";

const SAMPLE_HASH = "dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c";
const OTHER_HASH = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
const SAMPLE_BYTES = Buffer.from(
  Array.from({ length: 4096 }, (_, i) => i % 251),
);

function createMockUpstream({ slowDelayMs = 0, rejectHead = false, htmlMode = false, ignoreRange = false } = {}) {
  let activeUpstreamRequests = 0;
  let abortedUpstreamRequests = 0;
  let prewarmCalls = 0;

  const server = http.createServer((req, res) => {
    const createMatch = /^\/([0-9a-f]{40})\/create$/.exec(req.url || "");
    if (req.method === "POST" && createMatch) {
      prewarmCalls += 1;
      req.resume();
      res.writeHead(200, { "Content-Type": "application/json" });
      res.end('{"guessedFileIdx":1}');
      return;
    }

    const mediaMatch = /^\/([0-9a-f]{40})\/(\d+)$/.exec(req.url || "");
    if (!mediaMatch) {
      res.writeHead(404);
      res.end();
      return;
    }

    if (req.method === "HEAD" && rejectHead) {
      res.writeHead(405);
      res.end();
      return;
    }

    if (htmlMode) {
      res.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
      res.end("<html>not video</html>");
      return;
    }

    activeUpstreamRequests += 1;
    let finished = false;
    res.once("close", () => {
      if (!finished) abortedUpstreamRequests += 1;
      activeUpstreamRequests = Math.max(0, activeUpstreamRequests - 1);
    });

    const sendPayload = () => {
      if (res.destroyed) return;
      const range = req.headers.range;
      if (range && !ignoreRange) {
        const m = /^bytes=(\d+)-(\d*)$/.exec(range);
        if (!m) {
          res.writeHead(416, { "Content-Range": `bytes */${SAMPLE_BYTES.length}` });
          res.end();
          return;
        }
        const start = Number(m[1]);
        const end = m[2] ? Math.min(Number(m[2]), SAMPLE_BYTES.length - 1) : SAMPLE_BYTES.length - 1;
        if (start >= SAMPLE_BYTES.length || start > end) {
          res.writeHead(416, { "Content-Range": `bytes */${SAMPLE_BYTES.length}` });
          res.end();
          return;
        }
        const slice = SAMPLE_BYTES.subarray(start, end + 1);
        finished = true;
        res.writeHead(206, {
          "Content-Type": "video/mp4",
          "Accept-Ranges": "bytes",
          "Content-Range": `bytes ${start}-${end}/${SAMPLE_BYTES.length}`,
          "Content-Length": String(slice.length),
        });
        if (req.method === "HEAD") res.end();
        else res.end(slice);
        return;
      }

      finished = true;
      res.writeHead(200, {
        "Content-Type": "video/mp4",
        "Accept-Ranges": "bytes",
        "Content-Length": String(SAMPLE_BYTES.length),
      });
      if (req.method === "HEAD") res.end();
      else res.end(SAMPLE_BYTES);
    };

    if (slowDelayMs > 0) {
      const timer = setTimeout(sendPayload, slowDelayMs);
      res.once("close", () => clearTimeout(timer));
    } else {
      sendPayload();
    }
  });

  return {
    server,
    stats: () => ({ activeUpstreamRequests, abortedUpstreamRequests, prewarmCalls }),
    start() {
      return new Promise((resolve) => {
        server.listen(0, "127.0.0.1", () => {
          const addr = server.address();
          resolve(`http://127.0.0.1:${addr.port}`);
        });
      });
    },
    stop() {
      return new Promise((resolve) => {
        server.close(() => resolve());
        server.closeAllConnections?.();
      });
    },
  };
}

const silentLogger = { info() {}, warn() {}, error() {} };

test("parseRangeHeader validates standard single byte ranges", () => {
  assert.deepEqual(parseRangeHeader("bytes=0-99"), {
    raw: "bytes=0-99",
    start: 0,
    end: 99,
    suffix: null,
  });
  assert.deepEqual(parseRangeHeader("bytes=500-"), {
    raw: "bytes=500-",
    start: 500,
    end: null,
    suffix: null,
  });
  assert.deepEqual(parseRangeHeader("bytes=-256"), {
    raw: "bytes=-256",
    start: null,
    end: null,
    suffix: 256,
  });
  assert.equal(parseRangeHeader("bytes=100-50"), null);
  assert.equal(parseRangeHeader("bytes=-"), null);
  assert.equal(parseRangeHeader("bytes=0-10, 20-30"), null);
  assert.equal(parseRangeHeader("items=0-10"), null);
  assert.equal(parseRangeHeader("bytes=0-1024", 512), null);
  assert.equal(parseRangeHeader("bytes=0-511", 512)?.end, 511);
});

test("full gateway auth, allowlist, signed ticket, Range streaming, and security headers", async (t) => {
  const upstream = createMockUpstream();
  const upstreamUrl = await upstream.start();
  const codeA = generateAccessCode();
  const codeB = generateAccessCode();
  let nowSec = 1_700_000_000;

  const gateway = createGateway({
    host: "127.0.0.1",
    port: 0,
    upstreamUrl,
    ticketTtlSeconds: 120,
    prewarmTorrent: true,
    signingKey: "test-signing-key-for-unit-tests",
    logger: silentLogger,
    media: [
      { id: "demo", infoHash: SAMPLE_HASH, fileIndex: 1 },
      { id: "other", infoHash: OTHER_HASH, fileIndex: 0 },
    ],
    testers: {
      "tester-a": { sha256: hashCredential(codeA) },
      "tester-b": { sha256: hashCredential(codeB), allowedMedia: ["other"] },
    },
  });

  // Inject deterministic clock for ticket expiry test by wrapping Date.now isn't needed;
  // we'll create a short-TTL gateway separately below.
  const info = await gateway.start();
  t.after(async () => {
    await gateway.stop();
    await upstream.stop();
  });

  async function req(method, urlPath, headers = {}, body = null) {
    const res = await fetch(new URL(urlPath, info.url), {
      method,
      headers,
      body,
    });
    const buf = Buffer.from(await res.arrayBuffer());
    return { status: res.status, headers: res.headers, body: buf };
  }

  // 1. /healthz
  const health = await req("GET", "/healthz");
  assert.equal(health.status, 200);
  assert.equal(health.body.toString(), '{"status":"ok"}');
  assert.equal(health.headers.get("cache-control"), "private, no-store");
  assert.equal(health.headers.get("referrer-policy"), "no-referrer");
  assert.equal(health.headers.get("x-content-type-options"), "nosniff");

  const healthHead = await req("HEAD", "/healthz");
  assert.equal(healthHead.status, 200);
  assert.equal(healthHead.body.length, 0);
  assert.equal(healthHead.headers.get("content-length"), "15");

  assert.equal((await req("POST", "/healthz")).status, 405);

  // 2. /v1/status
  assert.equal((await req("GET", "/v1/status")).status, 401);
  assert.equal(
    (await req("GET", "/v1/status", { Authorization: "Bearer wrong-code-1234567890" })).status,
    401,
  );
  assert.equal(
    (await req("GET", "/v1/status", { Authorization: `Bearer ${codeA}` })).status,
    204,
  );

  // 3. /v1/playback-sessions validation & allowlist
  const authA = { Authorization: `Bearer ${codeA}`, "Content-Type": "application/json" };
  assert.equal((await req("POST", "/v1/playback-sessions", {}, "{}")).status, 401);
  assert.equal((await req("POST", "/v1/playback-sessions", authA, "{bad")).status, 400);
  assert.equal(
    (await req("POST", "/v1/playback-sessions", authA, JSON.stringify({ info_hash: "short", file_index: 0 }))).status,
    400,
  );
  assert.equal(
    (await req("POST", "/v1/playback-sessions", authA, JSON.stringify({ info_hash: SAMPLE_HASH, file_index: -2 }))).status,
    400,
  );
  assert.equal(
    (await req("POST", "/v1/playback-sessions", authA, JSON.stringify({ info_hash: SAMPLE_HASH, file_index: null }))).status,
    400,
  );
  assert.equal(
    (await req("POST", "/v1/playback-sessions", authA, JSON.stringify({ info_hash: OTHER_HASH, file_index: 2 }))).status,
    404,
  );
  assert.equal(
    (
      await req(
        "POST",
        "/v1/playback-sessions",
        { Authorization: `Bearer ${codeB}`, "Content-Type": "application/json" },
        JSON.stringify({ info_hash: SAMPLE_HASH, file_index: 1 }),
      )
    ).status,
    403,
  );

  const sessionRes = await req(
    "POST",
    "/v1/playback-sessions",
    authA,
    JSON.stringify({ info_hash: SAMPLE_HASH, file_index: 1 }),
  );
  assert.equal(sessionRes.status, 200);
  const { playback_path: playbackPath } = JSON.parse(sessionRes.body.toString());
  assert.ok(playbackPath.startsWith("media/demo?ticket="));
  assert.ok(!playbackPath.includes(codeA), "Access code must never appear in playback_path");

  // 4. Ticket hardening
  assert.equal((await req("GET", "/media/demo")).status, 403);
  assert.equal((await req("GET", `/${playbackPath}&extra=1`)).status, 403);
  assert.equal((await req("GET", `/${playbackPath.replace("media/demo", "media/other")}`)).status, 403);
  assert.equal((await req("GET", `/${playbackPath}x`)).status, 403);
  const rawTraversalStatus = await new Promise((resolve, reject) => {
    const r = http.request(
      { host: info.host, port: info.port, method: "GET", path: "/media/../v1/status?ticket=abc" },
      (resp) => {
        resp.resume();
        resolve(resp.statusCode);
      },
    );
    r.on("error", reject);
    r.end();
  });
  assert.equal(rawTraversalStatus, 403);

  // 5. Full GET, HEAD, and Range streaming (bounded, open-ended, suffix, 416)
  const full = await req("GET", `/${playbackPath}`);
  assert.equal(full.status, 200);
  assert.equal(full.headers.get("content-type"), "video/mp4");
  assert.equal(full.headers.get("accept-ranges"), "bytes");
  assert.deepEqual(full.body, SAMPLE_BYTES);

  const head = await req("HEAD", `/${playbackPath}`);
  assert.equal(head.status, 200);
  assert.equal(head.body.length, 0);
  assert.equal(head.headers.get("content-length"), String(SAMPLE_BYTES.length));

  const r1 = await req("GET", `/${playbackPath}`, { Range: "bytes=100-199" });
  assert.equal(r1.status, 206);
  assert.equal(r1.headers.get("content-range"), `bytes 100-199/${SAMPLE_BYTES.length}`);
  assert.deepEqual(r1.body, SAMPLE_BYTES.subarray(100, 200));

  const rOpen = await req("GET", `/${playbackPath}`, { Range: "bytes=4000-" });
  assert.equal(rOpen.status, 206);
  assert.equal(rOpen.headers.get("content-range"), `bytes 4000-4095/${SAMPLE_BYTES.length}`);
  assert.deepEqual(rOpen.body, SAMPLE_BYTES.subarray(4000));

  const rSuffix = await req("GET", `/${playbackPath}`, { Range: "bytes=-64" });
  assert.equal(rSuffix.status, 206);
  assert.equal(rSuffix.headers.get("content-range"), `bytes 4032-4095/${SAMPLE_BYTES.length}`);
  assert.deepEqual(rSuffix.body, SAMPLE_BYTES.subarray(4032));

  assert.equal((await req("GET", `/${playbackPath}`, { Range: "bytes=500-100" })).status, 416);
  assert.equal((await req("GET", `/${playbackPath}`, { Range: "bytes=0-1,2-3" })).status, 416);

  // Prewarm called once and cached across multiple range requests
  assert.equal(upstream.stats().prewarmCalls, 1);
  assert.ok(!nowSec || nowSec > 0);
});

test("expiry, live tester revocation, upstream HEAD fallback, and HTML rejection", async (t) => {
  const upstream = createMockUpstream({ rejectHead: true });
  const upstreamUrl = await upstream.start();
  const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), "kiwi-gateway-test-"));
  const cfgPath = path.join(tmpDir, "config.local.json");
  const code = generateAccessCode();

  fs.writeFileSync(
    cfgPath,
    JSON.stringify({
      testers: { ephemeral: { sha256: hashCredential(code) } },
      media: [{ id: "demo", infoHash: SAMPLE_HASH, fileIndex: 1 }],
    }),
  );

  const gateway = createGateway({
    configPath: cfgPath,
    host: "127.0.0.1",
    port: 0,
    upstreamUrl,
    ticketTtlSeconds: 1,
    prewarmTorrent: false,
    logger: silentLogger,
  });
  const info = await gateway.start();
  t.after(async () => {
    await gateway.stop();
    await upstream.stop();
    fs.rmSync(tmpDir, { recursive: true, force: true });
  });

  const auth = { Authorization: `Bearer ${code}`, "Content-Type": "application/json" };
  const sess = await fetch(new URL("/v1/playback-sessions", info.url), {
    method: "POST",
    headers: auth,
    body: JSON.stringify({ info_hash: SAMPLE_HASH, file_index: 1 }),
  });
  const { playback_path: playbackPath } = await sess.json();

  // HEAD falls back to GET bytes=0-0 when upstream rejects HEAD with 405
  const headFallback = await fetch(new URL(`/${playbackPath}`, info.url), { method: "HEAD" });
  assert.equal(headFallback.status, 206);
  assert.equal(headFallback.headers.get("content-type"), "video/mp4");

  // Live revocation by rewriting config.local.json without restarting the server
  fs.writeFileSync(cfgPath, JSON.stringify({ testers: {}, media: [] }));
  const futureMtime = new Date(Date.now() + 5000);
  fs.utimesSync(cfgPath, futureMtime, futureMtime);

  assert.equal(
    (await fetch(new URL("/v1/status", info.url), { headers: { Authorization: `Bearer ${code}` } })).status,
    401,
  );
  assert.equal((await fetch(new URL(`/${playbackPath}`, info.url))).status, 403);

  // HTML upstream rejection
  const htmlUpstream = createMockUpstream({ htmlMode: true });
  const htmlUrl = await htmlUpstream.start();
  const gw2 = createGateway({
    host: "127.0.0.1",
    port: 0,
    upstreamUrl: htmlUrl,
    prewarmTorrent: false,
    logger: silentLogger,
    media: [{ id: "demo", infoHash: SAMPLE_HASH, fileIndex: 1 }],
    testers: { t1: { sha256: hashCredential(code) } },
  });
  const info2 = await gw2.start();
  t.after(async () => {
    await gw2.stop();
    await htmlUpstream.stop();
  });

  const sess2 = await fetch(new URL("/v1/playback-sessions", info2.url), {
    method: "POST",
    headers: auth,
    body: JSON.stringify({ info_hash: SAMPLE_HASH, file_index: 1 }),
  });
  const { playback_path: p2 } = await sess2.json();
  const htmlResp = await fetch(new URL(`/${p2}`, info2.url));
  assert.equal(htmlResp.status, 502);
});

test("ticket expiry rejects expired tickets with 403", async (t) => {
  const upstream = createMockUpstream();
  const upstreamUrl = await upstream.start();
  const code = generateAccessCode();
  const gateway = createGateway({
    host: "127.0.0.1",
    port: 0,
    upstreamUrl,
    ticketTtlSeconds: 1,
    prewarmTorrent: false,
    logger: silentLogger,
    media: [{ id: "demo", infoHash: SAMPLE_HASH, fileIndex: 1 }],
    testers: { short: { sha256: hashCredential(code) } },
  });
  const info = await gateway.start();
  t.after(async () => {
    await gateway.stop();
    await upstream.stop();
  });

  const sess = await fetch(new URL("/v1/playback-sessions", info.url), {
    method: "POST",
    headers: { Authorization: `Bearer ${code}`, "Content-Type": "application/json" },
    body: JSON.stringify({ info_hash: SAMPLE_HASH, file_index: 1 }),
  });
  const { playback_path: playbackPath } = await sess.json();
  await new Promise((r) => setTimeout(r, 1150));
  const expiredResp = await fetch(new URL(`/${playbackPath}`, info.url));
  assert.equal(expiredResp.status, 403);
});

test("per-tester concurrency limit returns 429 and releases on client abort", async (t) => {
  const upstream = createMockUpstream({ slowDelayMs: 350 });
  const upstreamUrl = await upstream.start();
  const code = generateAccessCode();
  const gateway = createGateway({
    host: "127.0.0.1",
    port: 0,
    upstreamUrl,
    prewarmTorrent: false,
    maxConcurrentStreams: 4,
    maxConcurrentPerTester: 1,
    logger: silentLogger,
    media: [{ id: "demo", infoHash: SAMPLE_HASH, fileIndex: 1 }],
    testers: { slow: { sha256: hashCredential(code) } },
  });
  const info = await gateway.start();
  t.after(async () => {
    await gateway.stop();
    await upstream.stop();
  });

  const sess = await fetch(new URL("/v1/playback-sessions", info.url), {
    method: "POST",
    headers: { Authorization: `Bearer ${code}`, "Content-Type": "application/json" },
    body: JSON.stringify({ info_hash: SAMPLE_HASH, file_index: 1 }),
  });
  const { playback_path: playbackPath } = await sess.json();
  const mediaUrl = new URL(`/${playbackPath}`, info.url);

  // Open first request and abort it before completion
  const ac = new AbortController();
  const first = fetch(mediaUrl, { signal: ac.signal }).catch(() => null);
  await new Promise((r) => setTimeout(r, 60));

  // Second concurrent request should be rejected with 429
  const second = await fetch(mediaUrl);
  assert.equal(second.status, 429);

  ac.abort();
  await first;
  await new Promise((r) => setTimeout(r, 50));

  // After abort releases the slot, a new request succeeds
  const third = await fetch(mediaUrl);
  assert.equal(third.status, 200);
});
