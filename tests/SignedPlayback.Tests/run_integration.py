import os
import pathlib
import secrets
import subprocess
import threading
from gateway_fixture import Access, local_server

test_dir = pathlib.Path(__file__).resolve().parent
acl = Access(secrets.token_bytes(32))
code = secrets.token_urlsafe(32)
acl.add("integration-test", code)
with local_server(acl) as server:
    loop = threading.Thread(target=server.serve_forever, daemon=True)
    loop.start()
    try:
        env = dict(os.environ, KIWI_FIXTURE_URL=f"http://127.0.0.1:{server.server_port}/", KIWI_FIXTURE_CODE=code)
        subprocess.run(["dotnet", "run", "--project", str(test_dir), "--", "fixture"], env=env, check=True, timeout=90)
    finally:
        server.shutdown()
        loop.join()
