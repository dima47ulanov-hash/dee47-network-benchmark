#!/usr/bin/env bash
# Install on the existing Debian nginx VM after a verified site/config backup.
set -euo pipefail
stage=${1:?stage path is required}
backup=${2:?verified initial backup is required}
site=/var/www/dee47/vpn-benchmark
config=$(readlink -f /etc/nginx/sites-enabled/dee47)
test -f "$stage/windows-ru.png"
test -f "$stage/windows-en.png"
gzip -t "$backup"
tar -tzf "$backup" | grep -Fx 'var/www/dee47/vpn-benchmark/index.html' >/dev/null
before=$(mktemp -d /root/dee47-network-benchmark-backups/deploy.XXXXXX)
cp -a -- "$config" "$before/nginx"
cp -a -- "$site/index.html" "$before/index.html"

for user in dee47-windows-mirror dee47-windows-feedback; do
  if ! getent passwd "$user" >/dev/null; then
    useradd --system --user-group --no-create-home --shell /usr/sbin/nologin "$user"
  fi
done
install -d -o root -g root -m 0755 /usr/local/lib/dee47-windows /etc/dee47-windows /srv/dee47-windows-public
install -d -o dee47-windows-mirror -g dee47-windows-mirror -m 0755 /srv/dee47-windows{,/feed,/versions}
install -d -o dee47-windows-mirror -g dee47-windows-mirror -m 0700 /srv/dee47-windows/staging
ln -sfnT /srv/dee47-windows /srv/dee47-windows-public/windows-benchmark
install -m 0644 "$stage/mirror.py" "$stage/feedback.py" "$stage/speed.py" /usr/local/lib/dee47-windows
openssl pkey -pubin -inform DER -in "$stage/public-key.der" -out "$before/public-key.pem"
install -m 0644 "$before/public-key.pem" /etc/dee47-windows/public-key.pem
python3 -m py_compile /usr/local/lib/dee47-windows/{mirror,feedback,speed}.py
install -m 0644 "$stage/dee47-windows-mirror.service" "$stage/dee47-windows-mirror.timer" \
  "$stage/dee47-windows-feedback.service" "$stage/dee47-windows-speed.service" /etc/systemd/system
if ! test -f /srv/dee47-windows-public/benchmark-download.bin; then
  dd if=/dev/urandom of="$before/speed.bin" bs=1M count=12 status=none
  install -m 0644 "$before/speed.bin" /srv/dee47-windows-public/benchmark-download.bin
fi
printf 'ok\n' > "$before/speed.txt"
install -m 0644 "$before/speed.txt" /srv/dee47-windows-public/benchmark-ping.txt
include=/etc/dee47-windows/nginx-server.inc
if test -f "$include"; then cp -a "$include" "$before/include"; fi
install -m 0644 "$stage/windows-benchmark-server.inc" "$include"
limit=/etc/nginx/conf.d/dee47-windows-limit.conf
had_limit=no
if test -f "$limit"; then
  cp -a "$limit" "$before/limit"
  had_limit=yes
fi
cat > "$limit" <<'NGINX'
limit_req_zone $binary_remote_addr zone=dee47_windows_feedback:1m rate=2r/m;
limit_req_zone $binary_remote_addr zone=dee47_windows_speed:1m rate=20r/m;
limit_req_zone $binary_remote_addr zone=dee47_windows_speed_ping:1m rate=8r/s;
limit_conn_zone $binary_remote_addr zone=dee47_windows_speed_ip:1m;
limit_conn_zone $server_name zone=dee47_windows_speed_total:1m;
NGINX
rollback() {
  install -m 0644 "$before/nginx" "$config"
  install -m 0644 "$before/index.html" "$site/index.html"
  if test -f "$before/include"; then install -m 0644 "$before/include" "$include"; else rm -f -- "$include"; fi
  if test "$had_limit" = yes; then install -m 0644 "$before/limit" "$limit"; else rm -f -- "$limit"; fi
  nginx -t && systemctl reload nginx
}
trap rollback ERR
python3 - "$config" "$site" "$stage" <<'PY'
import os
import pathlib
import sys
import tempfile

config, site, stage = map(pathlib.Path, sys.argv[1:])

def replace(path, text):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as handle:
        temp = pathlib.Path(handle.name)
        try:
            handle.write(text.encode("utf-8"))
            handle.flush()
            os.fsync(handle.fileno())
            temp.chmod(0o644)
            os.replace(temp, path)
        finally:
            temp.unlink(missing_ok=True)

line = "    include /etc/dee47-windows/nginx-server.inc;"
text = config.read_text(encoding="utf-8")
if line not in text:
    anchor = "    root /var/www/dee47;"
    if text.count(anchor) != 1:
        raise ValueError("unexpected nginx site root")
    replace(config, text.replace(anchor, f"{anchor}\n{line}", 1))

page = site / "index.html"
text = page.read_text(encoding="utf-8")
if 'id="windows-app"' not in text:
    if text.count("</main>") != 1 or text.count("</head>") != 1:
        raise ValueError("unexpected existing HTML layout")
    section = (stage / "windows-section.html").read_text(encoding="utf-8")
    text = text.replace("</main>", section + "\n    </main>", 1)
    text = text.replace("</head>", '  <link rel="stylesheet" href="./windows.css">\n'
                       '  <script defer src="./windows.js"></script>\n</head>', 1)
    replace(page, text)
PY
# Static resources live outside the current VPN Benchmark scripts and styles.
for file in windows-ru.png windows-en.png windows.css windows.js; do
  install -m 0644 "$stage/$file" "$site/.$file.new"
  mv -fT "$site/.$file.new" "$site/$file"
done
nginx -t
systemctl daemon-reload
systemctl enable --now dee47-windows-feedback.service
systemctl enable --now dee47-windows-speed.service
systemctl enable --now dee47-windows-mirror.timer
systemctl reload nginx
host=(--resolve dee47.ru:443:127.0.0.1 --max-time 8 -fsS)
curl "${host[@]}" https://dee47.ru/vpn-benchmark/ -o "$before/after.html"
grep -Fq 'id="windows-app"' "$before/after.html"
for path in / /cluster.html /vpn-benchmark/resources.js /vpn-benchmark/probe.txt; do
  printf '%s ' "$path"
  curl "${host[@]}" "https://dee47.ru$path" -o "$before/content"
  sha256sum "$before/content" | cut -d ' ' -f1
done
systemctl is-active dee47-windows-feedback.service dee47-windows-speed.service dee47-windows-mirror.timer
trap - ERR
