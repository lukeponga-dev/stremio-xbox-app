"""Local-only integration smoke for one openly licensed WebTorrent sample.

This is not an Xbox endpoint. It uses short bounded reads from the existing
private Stremio backend and cannot open arbitrary torrent hashes or origins.
Film: Big Buck Bunny, (c) 2008 Blender Foundation, CC BY 3.0.
"""
import http.client
import json
import re
import secrets
import threading
from http.server import ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit

from gateway_fixture import Access, MEDIA, handler

ORIGIN = "stremio-server.tail2b8f8b.ts.net"
HASH = "dd8255ecdc7ca55fb0bbf81323d87062db1f6d1c"
INDEX = 1
FILE_SIZE = 276134947
LIMIT = 65536

def guarded_range(value):
    match = re.fullmatch(r"bytes=(\d{1,9})-(\d{1,9})", value or "")
    if match:
        start, end = map(int, match.groups())
        if 0 <= start <= end < FILE_SIZE and end-start+1 <= LIMIT:
            return start, end
    return None

def stremio_range(start, end):
    # Fixed TLS host and fixed path. No caller headers besides a validated range.
    upstream = http.client.HTTPSConnection(ORIGIN, timeout=40)
    try:
        upstream.request("GET", f"/{HASH}/{INDEX}",
                         headers={"Range": f"bytes={start}-{end}", "Accept-Encoding": "identity"})
        response = upstream.getresponse()
        expected = f"bytes {start}-{end}/{FILE_SIZE}"
        if response.status != 206 or response.getheader("Content-Range") != expected:
            raise ValueError(f"Private Stremio did not return the expected byte range (HTTP {response.status}).")
        media_type = response.getheader("Content-Type", "").split(";")[0].strip()
        if media_type not in ("video/mp4", "application/octet-stream"):
            raise ValueError("Private Stremio did not return MP4 data.")
        data = response.read(end-start+2)
        if len(data) != end-start+1:
            raise ValueError("Private Stremio returned a truncated or oversized range.")
        return data, expected
    finally:
        upstream.close()

def smoke_handler(access):
    Base = handler(access)
    class Smoke(Base):
        def do_POST(self):
            if self.path != "/v1/playback-sessions":
                return self.reply(404)
            try:
                length = int(self.headers.get("Content-Length", "0"))
                if not 0 < length <= 256:
                    return self.reply(400)
                body = self.rfile.read(length)
            except (TypeError, ValueError):
                return self.reply(400)
            auth = self.headers.get("Authorization", "")
            ticket = access.issue(auth[7:]) if auth.startswith("Bearer ") and len(auth) <= 256 else None
            if not ticket:
                return self.reply(401)
            try:
                if json.loads(body) != {"info_hash": HASH, "file_index": INDEX}:
                    return self.reply(404)
            except (TypeError, ValueError):
                return self.reply(400)
            return self.reply(200, json.dumps({"playback_path": "media/demo?ticket=" + ticket}).encode(),
                              Content_Type="application/json")

        def do_GET(self):
            if self.path == "/v1/status":
                return super().do_GET()
            if len(self.path) > 1024 or not self.path.startswith("/"):
                return self.reply(400)
            url = urlsplit(self.path)
            tickets = parse_qs(url.query).get("ticket", [])
            if len(tickets) != 1 or not access.valid(tickets[0], url.path):
                return self.reply(403)
            if self.command != "GET":
                return self.reply(405)
            selected = guarded_range(self.headers.get("Range"))
            if selected is None:
                return self.reply(416, Content_Range=f"bytes */{FILE_SIZE}")
            try:
                body, actual_range = stremio_range(*selected)
            except (OSError, http.client.HTTPException, ValueError) as exc:
                # The upstream URL contains no credential; print only the error type.
                print(f"Private Stremio range check: {type(exc).__name__}", flush=True)
                return self.reply(502)
            return self.reply(206, body, Content_Type="video/mp4", Content_Range=actual_range, Accept_Ranges="bytes")
    return Smoke

if __name__ == "__main__":
    access = Access(secrets.token_bytes(32), ttl=180)
    code = secrets.token_urlsafe(32)
    access.add("local-test", code)
    with ThreadingHTTPServer(("127.0.0.1", 0), smoke_handler(access)) as httpd:
        work = threading.Thread(target=httpd.serve_forever, daemon=True)
        work.start()
        def req(method, path, expected, headers=None, body=None):
            local = http.client.HTTPConnection("127.0.0.1", httpd.server_port, timeout=45)
            try:
                local.request(method, path, body, headers or {})
                reply = local.getresponse()
                assert reply.status == expected, f"{method}: expected {expected}, got {reply.status}"
                return reply.read(), reply.getheader("Content-Range")
            finally:
                local.close()
        try:
            auth = {"Authorization": f"Bearer {code}"}
            req("GET", "/v1/status", 401)
            req("GET", "/v1/status", 204, auth)
            req("POST", "/v1/playback-sessions", 404, auth, json.dumps({"info_hash": "a"*40, "file_index": INDEX}))
            raw, _ = req("POST", "/v1/playback-sessions", 200, auth, json.dumps({"info_hash": HASH, "file_index": INDEX}))
            path = "/" + json.loads(raw)["playback_path"]
            req("GET", "/media/demo", 403)
            req("GET", path, 416, {"Range": "bytes=0-65536"})
            for start in (0, 1048576, 65536):
                end = start + 4095
                data, actual = req("GET", path, 206, {"Range": f"bytes={start}-{end}"})
                assert len(data) == 4096 and actual == f"bytes {start}-{end}/{FILE_SIZE}"
                if start == 0:
                    assert b"ftyp" in data[:64], "Expected MP4 file signature"
                print(f"Verified signed Stremio range {start}-{end}: {actual}", flush=True)
            access.revoke("local-test")
            req("GET", path, 403, {"Range": "bytes=0-0"})
            print("Live private Stremio smoke passed; no Xbox or public endpoint tested.")
        finally:
            httpd.shutdown()
            work.join()
