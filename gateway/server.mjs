import crypto from "node:crypto";
import fs from "node:fs";
import http from "node:http";
import https from "node:https";
import path from "node:path";
import { fileURLToPath } from "node:url";

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

const TOKEN_CHAR_RE = /^[A-Za-z0-9_-]+$/;
const TICKET_CHAR_RE = /^[A-Za-z0-9_.-]+$/;
const HEX_HASH_RE = /^([0-9a-fA-F]{40}|[0-9a-fA-F]{64})$/;
const MEDIA_ID_RE = /^[A-Za-z0-9_-]{1,64}$/;
const SHA256_HEX_RE = /^[0-9a-fA-F]{64}$/;
const FORBIDDEN_MEDIA_TYPES = new Set([
  "text/html",
  "application/json",
  "application/xml",
  "application/xhtml+xml",
]);
const MAX_REQUEST_URL_LENGTH = 1024;
const MAX_SESSION_BODY_BYTES = 256;
const MAX_TICKET_LENGTH = 512;
const MAX_DYNAMIC_MEDIA_ENTRIES = 500;
const PREWARM_CACHE_TTL_MS = 10 * 60 * 1000;
const PREWARM_TIMEOUT_MS = 20000;

export function hashCredential(credential) {
  return crypto.createHash("sha256").update(credential, "utf8").digest("hex");
}

export function isValidCredentialFormat(credential) {
  return (
    typeof credential === "string" &&
    credential.length >= 16 &&
    credential.length <= 200 &&
    TOKEN_CHAR_RE.test(credential)
  );
}

export function generateAccessCode(bytes = 32) {
  return crypto.randomBytes(bytes).toString("base64url");
}

function timingSafeHexEqual(a, b) {
  if (typeof a !== "string" || typeof b !== "string") return false;
  if (a.length !== b.length || a.length === 0) return false;
  const bufA = Buffer.from(a, "utf8");
  const bufB = Buffer.from(b, "utf8");
  if (bufA.length !== bufB.length) return false;
  return crypto.timingSafeEqual(bufA, bufB);
}

function normalizeTesters(rawTesters) {
  const normalized = new Map();
  if (!rawTesters || typeof rawTesters !== "object") return normalized;
  for (const [name, value] of Object.entries(rawTesters)) {
    if (typeof name !== "string" || name.trim().length === 0) continue;
    if (typeof value === "string") {
      const digest = value.trim().toLowerCase();
      if (SHA256_HEX_RE.test(digest)) {
        normalized.set(name, { name, sha256: digest, allowedMedia: null, disabled: false });
      }
      continue;
    }
    if (value && typeof value === "object" && value.disabled !== true) {
      const digest = typeof value.sha256 === "string" ? value.sha256.trim().toLowerCase() : "";
      if (!SHA256_HEX_RE.test(digest)) continue;
      const allowedMedia = Array.isArray(value.allowedMedia)
        ? value.allowedMedia.filter((id) => typeof id === "string" && MEDIA_ID_RE.test(id))
        : null;
      normalized.set(name, { name, sha256: digest, allowedMedia, disabled: false });
    }
  }
  return normalized;
}

function normalizeMediaList(rawMedia) {
  const byId = new Map();
  const bySelection = new Map();
  if (!Array.isArray(rawMedia)) return { byId, bySelection };

  for (const entry of rawMedia) {
    if (!entry || typeof entry !== "object") continue;
    const id = typeof entry.id === "string" ? entry.id.trim() : "";
    const infoHash =
      typeof entry.infoHash === "string" ? entry.infoHash.trim().toLowerCase() : "";
    const fileIndex = entry.fileIndex ?? -1;
    if (
      !MEDIA_ID_RE.test(id) ||
      !HEX_HASH_RE.test(infoHash) ||
      !Number.isInteger(fileIndex) ||
      fileIndex < -1
    ) {
      continue;
    }
    const record = {
      id,
      infoHash,
      fileIndex,
      title: typeof entry.title === "string" ? entry.title : id,
    };
    byId.set(id, record);
    bySelection.set(`${infoHash}:${fileIndex}`, record);
  }
  return { byId, bySelection };
}

function normalizeUpstreamOrigin(rawUrl) {
  const parsed = new URL(rawUrl);
  if (parsed.protocol !== "http:" && parsed.protocol !== "https:") {
    throw new Error(`Unsupported upstream protocol: ${parsed.protocol}`);
  }
  if (parsed.username || parsed.password) {
    throw new Error("Upstream URL must not contain credentials.");
  }
  return parsed.origin;
}

function signPayload(publicPart, testerSha256, signingKey) {
  return crypto
    .createHmac("sha256", signingKey)
    .update(`${publicPart}.${testerSha256}`, "utf8")
    .digest("hex");
}

export function issueTicket({
  testerName,
  testerSha256,
  mediaId,
  ttlSeconds,
  signingKey,
  nowSeconds = Math.floor(Date.now() / 1000),
}) {
  const expires = Math.floor(nowSeconds) + Math.max(1, Math.floor(ttlSeconds));
  const nonce = crypto.randomBytes(9).toString("base64url");
  const resource = `media/${mediaId}`;
  const publicPart = Buffer.from(
    JSON.stringify([testerName, resource, expires, nonce]),
    "utf8",
  ).toString("base64url");
  const sig = signPayload(publicPart, testerSha256, signingKey);
  return { ticket: `${publicPart}.${sig}`, expires, resource };
}

export function verifyTicket({
  token,
  expectedMediaPath,
  testers,
  signingKey,
  nowSeconds = Math.floor(Date.now() / 1000),
}) {
  if (
    typeof token !== "string" ||
    token.length === 0 ||
    token.length > MAX_TICKET_LENGTH
  ) {
    return null;
  }
  const dotIndex = token.indexOf(".");
  if (dotIndex <= 0 || dotIndex !== token.lastIndexOf(".")) return null;

  const publicPart = token.slice(0, dotIndex);
  const suppliedSig = token.slice(dotIndex + 1);
  if (!TOKEN_CHAR_RE.test(publicPart) || !/^[0-9a-f]{64}$/i.test(suppliedSig)) {
    return null;
  }

  try {
    const decoded = Buffer.from(publicPart, "base64url").toString("utf8");
    const parsed = JSON.parse(decoded);
    if (!Array.isArray(parsed) || parsed.length !== 4) return null;
    const [testerName, resource, expires, nonce] = parsed;
    if (
      typeof testerName !== "string" ||
      typeof resource !== "string" ||
      !Number.isSafeInteger(expires) ||
      typeof nonce !== "string" ||
      nonce.length === 0
    ) {
      return null;
    }
    if (resource !== expectedMediaPath) return null;
    if (expires <= nowSeconds) return null;

    const tester = testers.get(testerName);
    if (!tester || tester.disabled) return null;

    const expectedSig = signPayload(publicPart, tester.sha256, signingKey);
    if (!timingSafeHexEqual(suppliedSig.toLowerCase(), expectedSig)) {
      return null;
    }

    const mediaId = expectedMediaPath.slice("media/".length);
    if (
      tester.allowedMedia &&
      tester.allowedMedia.length > 0 &&
      !tester.allowedMedia.includes("*") &&
      !tester.allowedMedia.includes(mediaId)
    ) {
      return null;
    }

    return { testerName, mediaId, expires };
  } catch {
    return null;
  }
}

/**
 * Parses a single RFC 9110 byte range: bytes=start-end, bytes=start-, or bytes=-suffix.
 * Returns { raw, start, end, suffix } or null if invalid.
 */
export function parseRangeHeader(headerValue, maxRangeBytes = 0) {
  if (typeof headerValue !== "string") return null;
  const trimmed = headerValue.trim();
  const match = /^bytes=(\d{0,12})-(\d{0,12})$/.exec(trimmed);
  if (!match) return null;

  const [, leftStr, rightStr] = match;
  if (leftStr === "" && rightStr === "") return null;

  if (leftStr === "") {
    const suffix = Number(rightStr);
    if (!Number.isSafeInteger(suffix) || suffix <= 0) return null;
    if (maxRangeBytes > 0 && suffix > maxRangeBytes) return null;
    return { raw: `bytes=-${suffix}`, start: null, end: null, suffix };
  }

  const start = Number(leftStr);
  if (!Number.isSafeInteger(start) || start < 0) return null;

  if (rightStr === "") {
    return { raw: `bytes=${start}-`, start, end: null, suffix: null };
  }

  const end = Number(rightStr);
  if (!Number.isSafeInteger(end) || end < start) return null;
  if (maxRangeBytes > 0 && end - start + 1 > maxRangeBytes) return null;

  return { raw: `bytes=${start}-${end}`, start, end, suffix: null };
}

function parseBearerCredential(authHeader) {
  if (typeof authHeader !== "string") return null;
  if (authHeader.length > 256 || !authHeader.startsWith("Bearer ")) return null;
  const credential = authHeader.slice("Bearer ".length);
  return isValidCredentialFormat(credential) ? credential : null;
}

function authenticateTester(authHeader, testers) {
  const credential = parseBearerCredential(authHeader);
  if (!credential) return null;
  const candidateDigest = Buffer.from(hashCredential(credential), "hex");
  let matched = null;
  for (const tester of testers.values()) {
    const storedDigest = Buffer.from(tester.sha256, "hex");
    if (
      storedDigest.length === candidateDigest.length &&
      crypto.timingSafeEqual(storedDigest, candidateDigest)
    ) {
      matched = tester;
    }
  }
  return matched;
}

function readRequestBody(req, maxBytes) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let total = 0;
    let settled = false;

    req.on("data", (chunk) => {
      if (settled) return;
      total += chunk.length;
      if (total > maxBytes) {
        settled = true;
        reject(Object.assign(new Error("Body too large"), { statusCode: 400 }));
        req.resume();
        return;
      }
      chunks.push(chunk);
    });
    req.on("end", () => {
      if (settled) return;
      settled = true;
      resolve(Buffer.concat(chunks).toString("utf8"));
    });
    req.on("error", (err) => {
      if (settled) return;
      settled = true;
      reject(err);
    });
  });
}

function parseMediaRoute(rawUrl) {
  if (
    typeof rawUrl !== "string" ||
    rawUrl.length === 0 ||
    rawUrl.length > MAX_REQUEST_URL_LENGTH ||
    !rawUrl.startsWith("/") ||
    rawUrl.includes("#") ||
    rawUrl.includes("\\")
  ) {
    return null;
  }

  const queryIndex = rawUrl.indexOf("?");
  const rawPath = queryIndex === -1 ? rawUrl : rawUrl.slice(0, queryIndex);
  const rawQuery = queryIndex === -1 ? "" : rawUrl.slice(queryIndex + 1);

  if (!rawPath.startsWith("/media/")) return null;
  const mediaId = rawPath.slice("/media/".length);
  if (!MEDIA_ID_RE.test(mediaId)) return null;

  if (rawQuery.length === 0) return null;
  const params = rawQuery.split("&");
  if (params.length !== 1 || !params[0].startsWith("ticket=")) return null;
  const ticket = params[0].slice("ticket=".length);
  if (ticket.length === 0 || !TICKET_CHAR_RE.test(ticket)) return null;

  return { mediaId, ticket, mediaPath: `media/${mediaId}` };
}

function sendReply(res, status, data = "", extraHeaders = {}, isHead = false, contentLengthOverride = null) {
  if (res.writableEnded || res.destroyed) return;
  const isBuffer = Buffer.isBuffer(data);
  const body = isBuffer ? data : Buffer.from(String(data), "utf8");
  const contentLength = contentLengthOverride ?? body.length;

  const headers = {
    "Cache-Control": "private, no-store",
    "Referrer-Policy": "no-referrer",
    "X-Content-Type-Options": "nosniff",
    Server: "kiwi-gateway",
    "Content-Length": String(contentLength),
    ...extraHeaders,
  };

  res.writeHead(status, headers);
  if (isHead || body.length === 0) {
    res.end();
  } else {
    res.end(body);
  }
}

function sanitizeLogPath(rawUrl) {
  if (typeof rawUrl !== "string") return "/";
  const queryIndex = rawUrl.indexOf("?");
  const pathOnly = queryIndex === -1 ? rawUrl : rawUrl.slice(0, queryIndex);
  return pathOnly.slice(0, 128);
}

export function loadConfig(options = {}) {
  const defaultConfigPath = fs.existsSync(path.join(__dirname, "config.local.json"))
    ? path.join(__dirname, "config.local.json")
    : path.join(__dirname, "config.example.json");

  const configPath = options.configPath || process.env.GATEWAY_CONFIG || defaultConfigPath;
  let fileConfig = {};
  if (configPath && fs.existsSync(configPath)) {
    fileConfig = JSON.parse(fs.readFileSync(configPath, "utf8"));
  }

  const cfg = {
    configPath,
    host: options.host ?? process.env.GATEWAY_HOST ?? fileConfig.host ?? "127.0.0.1",
    port: Number(options.port ?? process.env.GATEWAY_PORT ?? fileConfig.port ?? 18470),
    upstreamUrl: normalizeUpstreamOrigin(
      options.upstreamUrl ??
        process.env.STREMIO_UPSTREAM_URL ??
        fileConfig.upstreamUrl ??
        "http://127.0.0.1:11470",
    ),
    ticketTtlSeconds: Number(
      options.ticketTtlSeconds ??
        process.env.GATEWAY_TICKET_TTL ??
        fileConfig.ticketTtlSeconds ??
        1800,
    ),
    prewarmTorrent:
      options.prewarmTorrent ??
      (process.env.GATEWAY_PREWARM !== undefined
        ? process.env.GATEWAY_PREWARM !== "0"
        : fileConfig.prewarmTorrent ?? true),
    allowAllMedia:
      options.allowAllMedia ??
      (process.env.GATEWAY_ALLOW_ALL !== undefined
        ? process.env.GATEWAY_ALLOW_ALL === "1"
        : fileConfig.allowAllMedia ?? false),
    maxConcurrentStreams: Math.max(
      1,
      Number(
        options.maxConcurrentStreams ??
          process.env.GATEWAY_MAX_CONCURRENT ??
          fileConfig.maxConcurrentStreams ??
          8,
      ),
    ),
    maxConcurrentPerTester: Math.max(
      1,
      Number(
        options.maxConcurrentPerTester ??
          process.env.GATEWAY_MAX_CONCURRENT_PER_TESTER ??
          fileConfig.maxConcurrentPerTester ??
          4,
      ),
    ),
    maxRangeBytes: Math.max(
      0,
      Number(
        options.maxRangeBytes ??
          process.env.GATEWAY_MAX_RANGE_BYTES ??
          fileConfig.maxRangeBytes ??
          0,
      ),
    ),
    upstreamHeadersTimeoutMs: Math.max(
      1000,
      Number(
        options.upstreamHeadersTimeoutMs ??
          process.env.GATEWAY_UPSTREAM_HEADERS_TIMEOUT_MS ??
          fileConfig.upstreamHeadersTimeoutMs ??
          45000,
      ),
    ),
    upstreamIdleTimeoutMs: Math.max(
      1000,
      Number(
        options.upstreamIdleTimeoutMs ??
          process.env.GATEWAY_UPSTREAM_IDLE_TIMEOUT_MS ??
          fileConfig.upstreamIdleTimeoutMs ??
          30000,
      ),
    ),
    signingKey: options.signingKey ?? process.env.GATEWAY_SIGNING_KEY ?? null,
    tlsCertPath: options.tlsCertPath ?? process.env.GATEWAY_TLS_CERT ?? fileConfig.tlsCertPath ?? null,
    tlsKeyPath: options.tlsKeyPath ?? process.env.GATEWAY_TLS_KEY ?? fileConfig.tlsKeyPath ?? null,
    logger: options.logger ?? console,
    rawTesters: options.testers ?? fileConfig.testers ?? {},
    rawMedia: options.media ?? fileConfig.media ?? [],
  };

  if (!Number.isInteger(cfg.port) || cfg.port < 0 || cfg.port > 65535) {
    throw new Error(`Invalid gateway port: ${cfg.port}`);
  }
  if (!Number.isFinite(cfg.ticketTtlSeconds) || cfg.ticketTtlSeconds < 1) {
    throw new Error(`Invalid ticketTtlSeconds: ${cfg.ticketTtlSeconds}`);
  }

  return cfg;
}

function createUpstreamClient(upstreamOrigin) {
  const parsed = new URL(upstreamOrigin);
  const isHttps = parsed.protocol === "https:";
  const transport = isHttps ? https : http;
  const port = parsed.port ? Number(parsed.port) : isHttps ? 443 : 80;

  function request(method, pathAndQuery, { headers = {}, timeoutMs = 45000 } = {}) {
    return new Promise((resolve, reject) => {
      let settled = false;
      const req = transport.request(
        {
          hostname: parsed.hostname,
          port,
          method,
          path: pathAndQuery,
          headers: {
            "Accept-Encoding": "identity",
            ...headers,
          },
          timeout: timeoutMs,
        },
        (res) => {
          if (settled) {
            res.destroy();
            return;
          }
          settled = true;
          resolve({ req, res });
        },
      );

      req.on("timeout", () => {
        req.destroy(new Error("Upstream request timed out"));
      });
      req.on("error", (err) => {
        if (settled) return;
        settled = true;
        reject(err);
      });
      req.end();
    });
  }

  return { request, origin: parsed.origin };
}

export function createGateway(options = {}) {
  const config = loadConfig(options);
  const log = config.logger;
  const signingKey = config.signingKey
    ? Buffer.from(String(config.signingKey), "utf8")
    : crypto.randomBytes(32);

  const upstream = createUpstreamClient(config.upstreamUrl);
  const allowlist = normalizeMediaList(config.rawMedia);
  const dynamicMedia = new Map();
  const prewarmedAt = new Map();
  const prewarming = new Map();

  let activeStreams = 0;
  const activeByTester = new Map();
  let lastConfigMtimeMs =
    config.configPath && fs.existsSync(config.configPath)
      ? fs.statSync(config.configPath).mtimeMs
      : 0;

  function refreshConfigFromDisk() {
    if (!config.configPath || !fs.existsSync(config.configPath)) return;
    try {
      const stat = fs.statSync(config.configPath);
      if (stat.mtimeMs === lastConfigMtimeMs) return;
      const updated = JSON.parse(fs.readFileSync(config.configPath, "utf8"));
      if (updated && typeof updated === "object") {
        if (updated.testers && typeof updated.testers === "object") {
          config.rawTesters = updated.testers;
        }
        if (Array.isArray(updated.media)) {
          const nextMedia = normalizeMediaList(updated.media);
          allowlist.byId.clear();
          allowlist.bySelection.clear();
          for (const [k, v] of nextMedia.byId) allowlist.byId.set(k, v);
          for (const [k, v] of nextMedia.bySelection) allowlist.bySelection.set(k, v);
          config.rawMedia = updated.media;
        }
      }
      lastConfigMtimeMs = stat.mtimeMs;
    } catch (err) {
      log.warn?.(`[gateway] could not reload ${config.configPath}: ${err.message}`);
    }
  }

  function getTesters() {
    refreshConfigFromDisk();
    return normalizeTesters(config.rawTesters);
  }

  function resolveMediaRecord(mediaId) {
    refreshConfigFromDisk();
    return allowlist.byId.get(mediaId) ?? dynamicMedia.get(mediaId) ?? null;
  }

  function registerDynamicMedia(infoHash, fileIndex) {
    const suffix = fileIndex < 0 ? "auto" : String(fileIndex);
    const id = `h-${infoHash.slice(0, 12)}-${suffix}`;
    const record = { id, infoHash, fileIndex, title: id };
    if (!dynamicMedia.has(id) && dynamicMedia.size >= MAX_DYNAMIC_MEDIA_ENTRIES) {
      const oldestKey = dynamicMedia.keys().next().value;
      dynamicMedia.delete(oldestKey);
    }
    dynamicMedia.set(id, record);
    return record;
  }

  async function prewarmTorrentIfNeeded(infoHash, fileIndex) {
    if (!config.prewarmTorrent) return;
    const now = Date.now();
    const last = prewarmedAt.get(infoHash);
    if (last && now - last < PREWARM_CACHE_TTL_MS) return;

    if (prewarming.has(infoHash)) {
      await prewarming.get(infoHash);
      return;
    }

    const body = JSON.stringify({
      torrent: { info_hash: infoHash },
      guess_file_idx: fileIndex >= 0 ? false : {},
    });

    const job = (async () => {
      try {
        const { req, res } = await upstream.request("POST", `/${infoHash}/create`, {
          headers: {
            "Content-Type": "application/json",
            "Content-Length": String(Buffer.byteLength(body)),
          },
          timeoutMs: PREWARM_TIMEOUT_MS,
        });
        await new Promise((resolve) => {
          res.once("end", resolve);
          res.once("error", resolve);
          res.once("close", resolve);
          res.resume();
        });
        req.destroy();
        prewarmedAt.set(infoHash, Date.now());
      } catch (err) {
        log.warn?.(`[gateway] prewarm skipped for ${infoHash.slice(0, 8)}: ${err.message}`);
      } finally {
        prewarming.delete(infoHash);
      }
    })();

    prewarming.set(infoHash, job);
    await job;
  }

  function acquireStreamSlot(testerName) {
    const perTester = activeByTester.get(testerName) ?? 0;
    if (
      activeStreams >= config.maxConcurrentStreams ||
      perTester >= config.maxConcurrentPerTester
    ) {
      return null;
    }
    activeStreams += 1;
    activeByTester.set(testerName, perTester + 1);
    let released = false;
    return () => {
      if (released) return;
      released = true;
      activeStreams = Math.max(0, activeStreams - 1);
      const next = Math.max(0, (activeByTester.get(testerName) ?? 1) - 1);
      if (next === 0) activeByTester.delete(testerName);
      else activeByTester.set(testerName, next);
    };
  }

  const tlsOptions = config.tlsCertPath || config.tlsKeyPath
    ? (() => {
        if (!config.tlsCertPath || !config.tlsKeyPath) {
          throw new Error("Both tlsCertPath and tlsKeyPath must be provided to enable HTTPS.");
        }
        return {
          cert: fs.readFileSync(config.tlsCertPath),
          key: fs.readFileSync(config.tlsKeyPath),
        };
      })()
    : null;

  const server = tlsOptions
    ? https.createServer(tlsOptions, handleRequest)
    : http.createServer(handleRequest);

  async function handleRequest(req, res) {
    const startedAt = Date.now();
    const method = req.method || "GET";
    const rawUrl = req.url || "/";
    const logPath = sanitizeLogPath(rawUrl);

    let logTester = "-";
    res.once("finish", () => {
      const elapsed = Date.now() - startedAt;
      const rangeNote = req.headers.range ? ` range=${req.headers.range}` : "";
      log.info?.(
        `[gateway] ${method} ${logPath} -> ${res.statusCode} tester=${logTester} ${elapsed}ms${rangeNote}`,
      );
    });

    try {
      if (rawUrl === "/healthz") {
        if (method !== "GET" && method !== "HEAD") {
          return sendReply(res, 405, "", { Allow: "GET, HEAD" });
        }
        const healthBody = '{"status":"ok"}';
        return sendReply(
          res,
          200,
          method === "HEAD" ? "" : healthBody,
          { "Content-Type": "application/json" },
          method === "HEAD",
          Buffer.byteLength(healthBody),
        );
      }

      if (rawUrl === "/v1/status") {
        if (method !== "GET") {
          return sendReply(res, 405, "", { Allow: "GET" });
        }
        const tester = authenticateTester(req.headers.authorization, getTesters());
        if (!tester) return sendReply(res, 401);
        logTester = tester.name;
        return sendReply(res, 204);
      }

      if (rawUrl === "/v1/playback-sessions") {
        if (method !== "POST") {
          return sendReply(res, 405, "", { Allow: "POST" });
        }
        const tester = authenticateTester(req.headers.authorization, getTesters());
        if (!tester) return sendReply(res, 401);
        logTester = tester.name;

        let rawBody;
        try {
          rawBody = await readRequestBody(req, MAX_SESSION_BODY_BYTES);
        } catch {
          return sendReply(res, 400);
        }

        let selection;
        try {
          selection = JSON.parse(rawBody);
        } catch {
          return sendReply(res, 400);
        }
        if (!selection || typeof selection !== "object" || Array.isArray(selection)) {
          return sendReply(res, 400);
        }
        const keys = Object.keys(selection);
        if (keys.some((k) => k !== "info_hash" && k !== "file_index")) {
          return sendReply(res, 400);
        }
        const infoHash =
          typeof selection.info_hash === "string"
            ? selection.info_hash.trim().toLowerCase()
            : "";
        const fileIndex =
          selection.file_index === undefined ? -1 : selection.file_index;
        if (
          !HEX_HASH_RE.test(infoHash) ||
          typeof fileIndex !== "number" ||
          !Number.isInteger(fileIndex) ||
          fileIndex < -1
        ) {
          return sendReply(res, 400);
        }

        let mediaRecord =
          allowlist.bySelection.get(`${infoHash}:${fileIndex}`) ??
          dynamicMedia.get(`h-${infoHash.slice(0, 12)}-${fileIndex < 0 ? "auto" : fileIndex}`) ??
          null;

        if (!mediaRecord) {
          if (!config.allowAllMedia) {
            return sendReply(res, 404);
          }
          mediaRecord = registerDynamicMedia(infoHash, fileIndex);
        }

        if (
          tester.allowedMedia &&
          tester.allowedMedia.length > 0 &&
          !tester.allowedMedia.includes("*") &&
          !tester.allowedMedia.includes(mediaRecord.id)
        ) {
          return sendReply(res, 403);
        }

        const issued = issueTicket({
          testerName: tester.name,
          testerSha256: tester.sha256,
          mediaId: mediaRecord.id,
          ttlSeconds: config.ticketTtlSeconds,
          signingKey,
        });

        const payload = JSON.stringify({
          playback_path: `${issued.resource}?ticket=${issued.ticket}`,
        });
        return sendReply(res, 200, payload, { "Content-Type": "application/json" });
      }

      if (rawUrl.startsWith("/media/")) {
        if (method !== "GET" && method !== "HEAD") {
          return sendReply(res, 405, "", { Allow: "GET, HEAD" });
        }

        const parsedRoute = parseMediaRoute(rawUrl);
        if (!parsedRoute) {
          return sendReply(res, 403);
        }

        const verified = verifyTicket({
          token: parsedRoute.ticket,
          expectedMediaPath: parsedRoute.mediaPath,
          testers: getTesters(),
          signingKey,
        });
        if (!verified) {
          return sendReply(res, 403);
        }
        logTester = verified.testerName;

        const mediaRecord = resolveMediaRecord(parsedRoute.mediaId);
        if (!mediaRecord) {
          return sendReply(res, 404);
        }

        let parsedRange = null;
        if (req.headers.range !== undefined) {
          parsedRange = parseRangeHeader(req.headers.range, config.maxRangeBytes);
          if (!parsedRange) {
            return sendReply(res, 416);
          }
        }

        const releaseSlot = acquireStreamSlot(verified.testerName);
        if (!releaseSlot) {
          return sendReply(res, 429, "", { "Retry-After": "5" });
        }

        let slotReleased = false;
        const releaseOnce = () => {
          if (slotReleased) return;
          slotReleased = true;
          releaseSlot();
        };
        res.once("close", releaseOnce);
        res.once("finish", releaseOnce);

        await prewarmTorrentIfNeeded(mediaRecord.infoHash, mediaRecord.fileIndex);

        if (res.destroyed || req.destroyed) {
          return;
        }

        const upstreamPath = `/${mediaRecord.infoHash}/${mediaRecord.fileIndex}`;
        const upstreamHeaders = {};
        if (parsedRange) {
          upstreamHeaders.Range = parsedRange.raw;
        }

        let upstreamConn;
        try {
          upstreamConn = await upstream.request(method, upstreamPath, {
            headers: upstreamHeaders,
            timeoutMs: config.upstreamHeadersTimeoutMs,
          });
          if (method === "HEAD" && upstreamConn.res.statusCode === 405) {
            upstreamConn.req.destroy();
            upstreamConn.res.destroy();
            upstreamConn = await upstream.request("GET", upstreamPath, {
              headers: { Range: "bytes=0-0" },
              timeoutMs: config.upstreamHeadersTimeoutMs,
            });
          }
        } catch (err) {
          log.warn?.(
            `[gateway] upstream error for ${mediaRecord.id}: ${err.code || err.message}`,
          );
          return sendReply(res, 502, "", {}, method === "HEAD");
        }

        const { req: upstreamReq, res: upstreamRes } = upstreamConn;

        if (res.destroyed || req.destroyed) {
          upstreamReq.destroy();
          upstreamRes.destroy();
          return;
        }

        const rawContentType = String(upstreamRes.headers["content-type"] || "");
        const mediaType = rawContentType.split(";")[0].trim().toLowerCase();
        if (mediaType && FORBIDDEN_MEDIA_TYPES.has(mediaType)) {
          upstreamReq.destroy();
          upstreamRes.destroy();
          return sendReply(res, 502, "", {}, method === "HEAD");
        }

        const upstreamStatus = upstreamRes.statusCode || 502;
        if (upstreamStatus === 416) {
          const rangeHeader = upstreamRes.headers["content-range"];
          upstreamRes.resume();
          return sendReply(
            res,
            416,
            "",
            rangeHeader ? { "Content-Range": String(rangeHeader) } : {},
            method === "HEAD",
          );
        }

        if (parsedRange && upstreamStatus !== 206) {
          upstreamReq.destroy();
          upstreamRes.destroy();
          return sendReply(res, 502, "", {}, method === "HEAD");
        }

        if (upstreamStatus !== 200 && upstreamStatus !== 206) {
          upstreamReq.destroy();
          upstreamRes.destroy();
          return sendReply(res, 502, "", {}, method === "HEAD");
        }

        const responseHeaders = {
          "Cache-Control": "private, no-store",
          "Referrer-Policy": "no-referrer",
          "X-Content-Type-Options": "nosniff",
          Server: "kiwi-gateway",
          "Accept-Ranges": "bytes",
        };
        if (rawContentType) {
          responseHeaders["Content-Type"] = rawContentType;
        }
        if (upstreamRes.headers["content-length"] !== undefined) {
          responseHeaders["Content-Length"] = String(upstreamRes.headers["content-length"]);
        }
        if (upstreamRes.headers["content-range"] !== undefined) {
          responseHeaders["Content-Range"] = String(upstreamRes.headers["content-range"]);
        }

        res.writeHead(upstreamStatus, responseHeaders);

        if (method === "HEAD") {
          upstreamRes.resume();
          res.end();
          return;
        }

        // Abort upstream immediately when the player disconnects or seeks.
        const abortUpstream = () => {
          if (!res.writableFinished) {
            upstreamReq.destroy();
            upstreamRes.destroy();
          }
        };
        req.once("aborted", abortUpstream);
        res.once("close", abortUpstream);

        upstreamRes.setTimeout(config.upstreamIdleTimeoutMs, () => {
          upstreamReq.destroy(new Error("Upstream stream idle timeout"));
        });

        let streamed = 0;
        const limitBytes = config.maxRangeBytes;
        upstreamRes.on("data", (chunk) => {
          streamed += chunk.length;
          if (limitBytes > 0 && streamed > limitBytes) {
            upstreamReq.destroy();
            upstreamRes.destroy();
            res.destroy();
          }
        });

        upstreamRes.on("error", () => {
          if (!res.writableEnded) res.destroy();
        });

        upstreamRes.pipe(res);
        return;
      }

      return sendReply(res, 404);
    } catch (err) {
      log.error?.(`[gateway] unhandled error on ${method} ${logPath}: ${err.message}`);
      if (!res.headersSent) {
        return sendReply(res, 500);
      }
      if (!res.writableEnded) res.destroy();
    }
  }

  return {
    server,
    config,
    allowlist,
    start() {
      return new Promise((resolve, reject) => {
        server.once("error", reject);
        server.listen(config.port, config.host, () => {
          server.off("error", reject);
          const addr = server.address();
          resolve({
            host: addr.address,
            port: addr.port,
            protocol: tlsOptions ? "https" : "http",
            url: `${tlsOptions ? "https" : "http"}://${addr.address}:${addr.port}/`,
          });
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

function parseCliArgs(argv) {
  const opts = {};
  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i];
    if (arg === "--config" && argv[i + 1]) opts.configPath = argv[++i];
    else if (arg === "--host" && argv[i + 1]) opts.host = argv[++i];
    else if (arg === "--port" && argv[i + 1]) opts.port = Number(argv[++i]);
    else if (arg === "--upstream" && argv[i + 1]) opts.upstreamUrl = argv[++i];
    else if (arg === "--ticket-ttl" && argv[i + 1]) opts.ticketTtlSeconds = Number(argv[++i]);
    else if (arg === "--max-range-bytes" && argv[i + 1]) opts.maxRangeBytes = Number(argv[++i]);
    else if (arg === "--tls-cert" && argv[i + 1]) opts.tlsCertPath = argv[++i];
    else if (arg === "--tls-key" && argv[i + 1]) opts.tlsKeyPath = argv[++i];
    else if (arg === "--allow-all") opts.allowAllMedia = true;
    else if (arg === "--no-prewarm") opts.prewarmTorrent = false;
    else if (arg === "--help" || arg === "-h") {
      console.log(`Usage: node gateway/server.mjs [options]

Options:
  --config <path>           JSON config file (defaults to gateway/config.local.json if present)
  --host <ip>               Bind host (default: 127.0.0.1)
  --port <port>             Bind port (default: 18470)
  --upstream <url>          Private Stremio server origin (default: http://127.0.0.1:11470)
  --ticket-ttl <seconds>    Playback ticket lifetime in seconds (default: 1800)
  --max-range-bytes <n>     Max bytes per Range request, 0 = unlimited (default: 0)
  --tls-cert <path>         PEM TLS certificate path (enables HTTPS with --tls-key)
  --tls-key <path>          PEM TLS private key path (enables HTTPS with --tls-cert)
  --allow-all               Allow any valid info_hash/file_index (dev only; default: strict allowlist)
  --no-prewarm              Skip POST /<hash>/create warm-up before proxying media
`);
      process.exit(0);
    }
  }
  return opts;
}

const isMain =
  process.argv[1] && path.resolve(process.argv[1]) === path.resolve(__filename);

if (isMain) {
  const cliOpts = parseCliArgs(process.argv.slice(2));
  const gateway = createGateway(cliOpts);
  const info = await gateway.start();
  const testerCount = Object.keys(gateway.config.rawTesters || {}).length;
  console.log(
    `[gateway] listening on ${info.url} -> upstream ${gateway.config.upstreamUrl} ` +
      `(testers=${testerCount}, media=${gateway.allowlist.byId.size}, allowAll=${gateway.config.allowAllMedia}, ttl=${gateway.config.ticketTtlSeconds}s)`,
  );

  const shutdown = async () => {
    console.log("[gateway] shutting down...");
    await gateway.stop();
    process.exit(0);
  };
  process.once("SIGINT", shutdown);
  process.once("SIGTERM", shutdown);
}
