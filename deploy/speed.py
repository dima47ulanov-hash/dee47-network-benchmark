#!/usr/bin/env python3
"""Receive a bounded HTTPS test transfer forwarded by nginx on loopback."""
import http.server
import socket
import time

SAMPLE = 12 * 1024 * 1024


class Upload(http.server.BaseHTTPRequestHandler):
    def log_message(self, fmt, *values):
        return

    def do_POST(self):
        if self.path != "/windows-benchmark/speed/upload":
            self.send_error(404)
            return
        if self.headers.get("Content-Length") != str(SAMPLE) or self.headers.get_content_type() != "application/octet-stream":
            self.send_error(400)
            return
        self.connection.settimeout(8)
        deadline = time.monotonic() + 40
        remaining = SAMPLE
        try:
            while remaining > 0:
                if time.monotonic() > deadline:
                    self.send_error(408)
                    return
                chunk = self.rfile.read1(min(65536, remaining))
                if not chunk:
                    self.send_error(400)
                    return
                remaining -= len(chunk)
        except (socket.timeout, ConnectionError):
            return
        self.send_response(204)
        self.send_header("Cache-Control", "no-store")
        self.end_headers()


if __name__ == "__main__":
    http.server.ThreadingHTTPServer(("127.0.0.1", 18106), Upload).serve_forever()
