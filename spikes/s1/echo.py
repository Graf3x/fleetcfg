# Spike S1 (throwaway): shows what a Fleet app sees of each request, and a fingerprint of
# the canary key so a rotation can be observed without printing the value.
import hashlib
import json
import os
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

STARTED = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())


def canary():
    value = os.environ.get("FCFG_CANARY", "")
    if not value:
        return {"set": False}
    return {"set": True, "length": len(value), "sha256_8": hashlib.sha256(value.encode()).hexdigest()[:8]}


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == "/health":
            body = {"status": "ok"}
        else:
            body = {
                "remote_addr": self.client_address[0],
                "path": self.path,
                "headers": dict(self.headers.items()),
                "container_started": STARTED,
                "canary": canary(),
            }
        data = json.dumps(body, indent=1).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def log_message(self, fmt, *args):
        print(self.client_address[0], fmt % args, flush=True)


ThreadingHTTPServer(("0.0.0.0", 8080), Handler).serve_forever()
