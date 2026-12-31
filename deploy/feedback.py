#!/usr/bin/env python3
"""Receive anonymous reports into a private, bounded moderation inbox."""
import datetime as dt
import http.server
import json
import os
import pathlib
import re
import urllib.request
import uuid

INBOX = pathlib.Path(os.environ.get("DEE47_FEEDBACK_INBOX", "/var/lib/dee47-windows-feedback/pending"))
SIZE_LIMIT = 48_000
QUEUE_LIMIT = 500


def normalize(data):
    if not isinstance(data, dict) or set(data) - {"title", "kind", "message", "diagnostics"}:
        raise ValueError("invalid body")
    kind, title, message = (data.get(key) for key in ("kind", "title", "message"))
    if kind not in ("bug", "feature") or not isinstance(title, str) or not isinstance(message, str):
        raise ValueError("invalid fields")
    title, message = title.strip(), message.strip()
    if not 3 <= len(title) <= 100 or not 10 <= len(message) <= 4000:
        raise ValueError("invalid field length")
    diagnostics = data.get("diagnostics")
    if diagnostics is not None:
        if not isinstance(diagnostics, dict) or set(diagnostics) != {
            "version", "windowsBuild", "arch", "savedBenchmarks", "savedGameSessions"
        }:
            raise ValueError("unexpected diagnostic fields")
        version = diagnostics["version"]
        if not isinstance(version, str) or not re.fullmatch(r"[0-9A-Za-z.+-]{1,48}", version):
            raise ValueError("invalid version")
        if diagnostics["arch"] != "X64":
            raise ValueError("unsupported diagnostic architecture")
        for key in ("windowsBuild", "savedBenchmarks", "savedGameSessions"):
            if type(diagnostics[key]) is not int or not 0 <= diagnostics[key] <= 1_000_000:
                raise ValueError("diagnostic count out of range")
    return {"kind": kind, "title": title, "message": message, "diagnostics": diagnostics}


class FeedbackHandler(http.server.BaseHTTPRequestHandler):
    server_version = "dee47-feedback"

    def log_message(self, fmt, *values):
        # The moderation inbox stores no source IP, user agent, or request headers.
        return

    def send_json(self, status, data):
        block = json.dumps(data, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Content-Length", str(len(block)))
        self.end_headers()
        self.wfile.write(block)

    def do_POST(self):
        if self.path != "/api/windows-benchmark/feedback":
            self.send_json(404, {"error": "not_found"})
            return
        if self.headers.get("Origin") or self.headers.get_content_type() != "application/json":
            self.send_json(415, {"error": "json_client_required"})
            return
        try:
            count = int(self.headers.get("Content-Length", "0"))
        except ValueError:
            count = 0
        if not 1 <= count <= SIZE_LIMIT:
            self.send_json(413, {"error": "size_limit"})
            return
        try:
            report = normalize(json.loads(self.rfile.read(count).decode("utf-8")))
        except (ValueError, RecursionError, UnicodeError):
            self.send_json(400, {"error": "invalid_report"})
            return
        try:
            if sum(1 for _ in INBOX.glob("*.json")) >= QUEUE_LIMIT:
                self.send_json(503, {"error": "queue_full"})
                return
            report_id = uuid.uuid4().hex
            report["id"] = report_id
            report["received"] = dt.datetime.now(dt.timezone.utc).isoformat()
            stage = INBOX / f"{report_id}.tmp"
            with stage.open("x", encoding="utf-8") as writer:
                json.dump(report, writer, ensure_ascii=False)
                writer.flush()
                os.fsync(writer.fileno())
            stage.replace(INBOX / f"{report_id}.json")
        except OSError:
            self.send_json(503, {"error": "inbox_unavailable"})
            return
        self.send_json(201, {"id": report_id})
        notify(report_id, report["kind"])


def notify(report_id, kind):
    token = os.environ.get("DEE47_TELEGRAM_BOT", "")
    chat = os.environ.get("DEE47_TELEGRAM_CHAT", "")
    if not token or not chat:
        return
    if not re.fullmatch(r"[0-9]+:[A-Za-z0-9_-]+", token):
        print("Telegram notification skipped: invalid configuration", flush=True)
        return
    body = json.dumps({"chat_id": chat, "text": f"dee47 Network Benchmark: {kind} · {report_id}"}).encode("utf-8")
    request = urllib.request.Request(f"https://api.telegram.org/bot{token}/sendMessage", data=body,
                                     headers={"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(request, timeout=3) as response:
            response.read(4096)
    except OSError:
        print("Telegram notification failed", flush=True)


if __name__ == "__main__":
    os.umask(0o077)
    INBOX.mkdir(parents=True, exist_ok=True)
    port = int(os.environ.get("DEE47_FEEDBACK_PORT", "18105"))
    server = http.server.HTTPServer(("127.0.0.1", port), FeedbackHandler)
    server.timeout = 10
    server.serve_forever()
