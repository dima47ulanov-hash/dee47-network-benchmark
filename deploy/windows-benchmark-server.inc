location = /api/windows-benchmark/feedback {
    limit_req zone=dee47_windows_feedback burst=3 nodelay;
    limit_req_status 429;
    client_max_body_size 48k;
    client_body_timeout 8s;
    proxy_connect_timeout 3s;
    proxy_read_timeout 10s;
    proxy_pass http://127.0.0.1:18105;
    proxy_set_header Host localhost;
    access_log off;
    error_log /var/log/nginx/error.log error;
}

location ~ ^/windows-benchmark/feed/(stable|beta)\.json$ {
    root /srv/dee47-windows-public;
    try_files $uri =404;
    default_type application/json;
    add_header Cache-Control "no-cache, must-revalidate" always;
    add_header X-Content-Type-Options nosniff always;
}

location ~ ^/windows-benchmark/versions/v[0-9][0-9A-Za-z.-]*/[0-9A-Za-z][0-9A-Za-z._-]*$ {
    root /srv/dee47-windows-public;
    try_files $uri =404;
    add_header Cache-Control "public, max-age=31536000, immutable";
    add_header X-Content-Type-Options nosniff always;
}

location /windows-benchmark/ {
    return 404;
}

location = /windows-benchmark/speed/download.bin {
    alias /srv/dee47-windows-public/benchmark-download.bin;
    default_type application/octet-stream;
    limit_conn dee47_windows_speed_ip 4;
    limit_conn dee47_windows_speed_total 12;
    limit_conn_status 429;
    limit_req zone=dee47_windows_speed burst=4 nodelay;
    limit_req_status 429;
    limit_rate 16m;
    gzip off;
    add_header Cache-Control no-store always;
    access_log off;
}

location = /windows-benchmark/speed/upload {
    limit_conn dee47_windows_speed_ip 4;
    limit_conn dee47_windows_speed_total 12;
    limit_conn_status 429;
    limit_req zone=dee47_windows_speed burst=4 nodelay;
    limit_req_status 429;
    client_max_body_size 12m;
    client_body_timeout 8s;
    proxy_request_buffering off;
    proxy_http_version 1.1;
    proxy_read_timeout 45s;
    proxy_pass http://127.0.0.1:18106;
    access_log off;
}

location = /windows-benchmark/speed/ping {
    alias /srv/dee47-windows-public/benchmark-ping.txt;
    limit_req zone=dee47_windows_speed_ping burst=16 nodelay;
    limit_req_status 429;
    add_header Cache-Control no-store always;
    access_log off;
}
