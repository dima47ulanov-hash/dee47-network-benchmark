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
