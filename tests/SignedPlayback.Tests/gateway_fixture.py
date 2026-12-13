"""Loopback-only Kiwi Cloud beta auth spike. Synthetic fixture, not a Stremio relay."""
import base64
import hashlib
import hmac
import json
import re
import secrets
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import urlsplit, parse_qs

FIXTURE = b"0123456789" * 100
MEDIA = "/media/demo"

class Access:
    def __init__(self, key, clock=time.time, ttl=1800):
        self.key, self.clock, self.ttl = key, clock, ttl
        self.testers = {}

    def add(self, tester, credential):
        self.testers[tester] = hashlib.sha256(credential.encode()).hexdigest()

    def revoke(self, tester):
        self.testers.pop(tester, None)

    def tester_for(self, supplied):
        digest = hashlib.sha256(supplied.encode()).hexdigest()
        return next((name for name, saved in self.testers.items()
                     if hmac.compare_digest(saved, digest)), None)

    def issue(self, supplied):
        tester = self.tester_for(supplied)
        digest = self.testers.get(tester)
        if tester is None:
            return None
        expires = int(self.clock()) + self.ttl
        # Bind the signature to the current credential without publishing the digest.
        public = base64.urlsafe_b64encode(json.dumps([tester, MEDIA, expires]).encode()).decode().rstrip("=")
        return public + "." + self.sign(public, digest)

    def sign(self, public, digest):
        return hmac.new(self.key, (public + "." + digest).encode(), "sha256").hexdigest()

    def valid(self, token, path):
        if not 0 < len(token) <= 512:
            return False
        try:
            public, signature = token.split(".", 1)
            tester, resource, expires = json.loads(base64.urlsafe_b64decode(public + "=" * (-len(public) % 4)))
            if type(tester) is not str or type(expires) is not int:
                return False
            digest = self.testers.get(tester)
            return bool(digest and resource == path == MEDIA and expires > self.clock()
                        and hmac.compare_digest(signature, self.sign(public, digest)))
        except (ValueError, TypeError, UnicodeError):
            return False

def handler(access):
    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass  # Never log the URL or authorization header.
        def reply(self, status, data=b"", **headers):
            self.send_response(status)
            self.send_header("Cache-Control", "private, no-store")
            self.send_header("Referrer-Policy", "no-referrer")
            self.send_header("Content-Length", str(len(data)))
            for name, value in headers.items():
                self.send_header(name.replace("_", "-"), value)
            self.end_headers()
            if self.command != "HEAD":
                self.wfile.write(data)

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
            if not auth.startswith("Bearer ") or len(auth) > 256:
                return self.reply(401)
            token = access.issue(auth[7:])
            if not token:
                return self.reply(401)
            try:
                selection = json.loads(body)
                if selection != {"info_hash": "a" * 40, "file_index": 0}:
                    return self.reply(404)
            except (TypeError, ValueError):
                return self.reply(400)
            return self.reply(200, json.dumps({"playback_path": "media/demo?ticket=" + token}).encode(),
                              Content_Type="application/json")

        def do_HEAD(self):
            self.do_GET()

        def do_GET(self):
            if len(self.path) > 1024 or not self.path.startswith("/"):
                return self.reply(400)
            if self.path == "/v1/status":
                auth = self.headers.get("Authorization", "")
                return self.reply(204 if auth.startswith("Bearer ") and len(auth) <= 256 and access.tester_for(auth[7:]) else 401)
            url = urlsplit(self.path)
            tickets = parse_qs(url.query).get("ticket", [])
            if len(tickets) != 1 or not access.valid(tickets[0], url.path):
                return self.reply(403)
            header = self.headers.get("Range")
            if header is None:
                return self.reply(200, FIXTURE, Accept_Ranges="bytes", Content_Type="application/octet-stream")
            match = re.fullmatch(r"bytes=(\d{0,12})-(\d{0,12})", header)
            size = len(FIXTURE)
            if match and any(match.groups()):
                left, right = match.groups()
                if left:
                    start = int(left)
                    end = min(int(right), size - 1) if right else size - 1
                else:
                    start, end = max(0, size - int(right)), size - 1
                if 0 <= start <= end < size:
                    return self.reply(206, FIXTURE[start:end+1], Accept_Ranges="bytes",
                                      Content_Type="application/octet-stream",
                                      Content_Range=f"bytes {start}-{end}/{size}")
            return self.reply(416, Content_Range=f"bytes */{size}")
    return Handler

def local_server(access):
    return ThreadingHTTPServer(("127.0.0.1", 0), handler(access))

if __name__ == "__main__":
    import http.client
    import threading
    now = [1000]
    acl = Access(secrets.token_bytes(32), lambda: now[0])
    secret = secrets.token_urlsafe(32)
    acl.add("tester-a", secret)
    with local_server(acl) as server:
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        def req(method, path, expected, headers=None):
            conn = http.client.HTTPConnection("127.0.0.1", server.server_port, timeout=2)
            try:
                body = json.dumps({"info_hash": "a" * 40, "file_index": 0}) if method == "POST" else None
                conn.request(method, path, body=body, headers=headers or {})
                r = conn.getresponse()
                result = (r.read(), r.getheader("Content-Range"))
                assert r.status == expected, (method, r.status, expected)
                return result
            finally:
                conn.close()
        try:
            req("POST", "/v1/playback-sessions", 401)
            req("POST", "/v1/playback-sessions", 401, {"Authorization": "Bearer wrong"})
            auth = {"Authorization": "Bearer " + secret}
            req("GET", "/v1/status", 401)
            req("GET", "/v1/status", 204, auth)
            path = json.loads(req("POST", "/v1/playback-sessions", 200, auth)[0])["playback_path"]
            path = "/" + path
            assert secret not in path
            assert req("GET", path, 200)[0] == FIXTURE
            req("HEAD", path, 200)
            assert req("GET", path, 206, {"Range": "bytes=100-199"}) == (FIXTURE[100:200], "bytes 100-199/1000")
            assert req("GET", path, 206, {"Range": "bytes=20-29"})[0] == FIXTURE[20:30]
            req("GET", path, 416, {"Range": "bytes=1001-"})
            req("GET", path.replace("/demo", "/other"), 403)
            req("GET", path[:-1] + ("0" if path[-1] != "0" else "1"), 403)
            now[0] += acl.ttl
            req("GET", path, 403)
            path = json.loads(req("POST", "/v1/playback-sessions", 200, auth)[0])["playback_path"]
            path = "/" + path
            acl.revoke("tester-a")
            req("GET", path, 403)
            req("POST", "/v1/playback-sessions", 401, auth)
            print("Fixture checks passed: status, prepare, media scope, range, expiry, revocation")
        finally:
            server.shutdown()
            worker.join()
