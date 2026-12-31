# Methodology

## Routes and latency

Round-trip time (RTT) is the time to exchange a request and its response. A “ping” might mean ICMP Echo, a VPN proxy check, an HTTP request, or the game's own protocol RTT. Compare values only when the protocol, endpoint, and settings match. Jitter here means the mean absolute difference between consecutive successful samples. A failed sample breaks the pair.

A VPN can change egress, transit providers, address family and resolver. If a direct game route takes 95 ms and the full tunnel route uses better peering, the latter could take 72 ms. Another VPN could take 120 ms. The direct RTT and RTT to the VPN do not add up to the new path.

```
Direct       PC ── ISP ── transit A ── game server
VPN          PC ══ tunnel ══ VPN exit ── transit B ── game server
Split route  browser → system proxy; game → regular route (example)
```

Happ, Incy and similar clients can check different targets, proxies or protocols. A 30 ms proxy check gives no guarantee about the game server. With split routing, rules can depend on the executable, destination, or protocol. Verify which rules and paths apply to the benchmark and game.

| Test | What is timed | Interpretation |
| --- | --- | --- |
| ICMP | Echo Request / Reply RTT to a selected IP, from Windows. | Filtering and rate limiting can cause missing replies. |
| TCP | Connection establishment to an IP and port after resolution. | Refusal or timeout is a failed attempt. |
| TLS | Authenticated TLS handshake after TCP, using Windows trust. | DNS and TCP phases are separate. |
| HTTP GET / HEAD | Request to response headers on the configured URL. 2xx and 3xx count as responses. Redirects are not followed. | Proxies, caches, connection reuse and CDNs can affect results. Service functionality and full page loads are separate checks. |
| DNS | Time until the Windows resolver returns addresses, optionally filtered to IPv4 or IPv6. | Resolver cache and hosts entries may respond. A DoH endpoint in the catalog is timed as HTTP. |
| UDP echo | Matching reply from an authorized UDP echo endpoint. | Missing echoes among sent datagrams measure round-trip echo loss within the deadline. The lost direction and third-party UDP behavior are unknown. |
| Traceroute | IPv4 echo with increasing TTL. The reply address and final destination RTT are recorded when available. | A missing hop reply can reflect router policy. |
| Speedtest | Total successful transfer bits divided by phase duration. Two 12 MiB streams in each direction. | Effective throughput to that server, with those byte sizes and flows. Windows link rate is a separate measurement. |
| Bufferbloat | Median loaded HTTP timing minus median idle HTTP timing, separately for download and upload. | At least three successful samples per compared phase. An increase suggests queueing somewhere on the measured path. |

HTTP uses the system proxy supported by .NET. Direct sockets and ICMP follow the OS route. Per-application proxy configuration can yield different paths. Geographic names come from provider evidence or the web catalog. A CDN / Anycast endpoint does not imply a particular physical server.

## Statistics and VPN comparisons

Minimum and maximum are the extremes of successful observations. The mean is sensitive to outliers. Median or P50 describes typical latency. P95 and P99 describe the slow tail using linear interpolation between sorted observations. The tail needs a larger sample. Failure percentage includes attempted requests. Echo misses include sent requests with a reply or time limit. Latency and failure can tell different stories.

1. Keep the device, network interface, endpoints, protocols, timeouts, worker count and cadence constant.
2. Record an ordinary connection. Switch each VPN manually and let the connection settle before repeating the test.
3. Repeat at a different time. Consider reachability, jitter, and P95 alongside the median.
4. Select a baseline for absolute and relative deltas. Only common comparable series enter the score. Relative median gives 80% of each weighted score and observed stability 20%, multiplied by the success fraction. The stability contribution is zero when it cannot be measured.

## Game host and Photon

A P2P game can exchange data directly between peers. A dedicated server runs the simulation. A cloud relay receives a client's data and sends it over other clients' connections. In a game where the host is authoritative, delays or congestion on the host's network can affect other players even while their own links to the cloud are healthy. Session role is a manual label.

Photon identifies R.E.P.O. as a Fusion Shared Mode game. Photon Cloud relays state snapshots, while clients share authority over objects. The path of the client that controls an object can affect how quickly its updates reach the other players. The room creator label alone cannot establish that the game's traffic traverses that player's machine.

Photon documents regions and a Best Region selection method for available regions in a Photon AppId. Protocols and server roles determine ports. A process peer IP and port alone cannot verify the R.E.P.O. region or game RTT. The infrastructure check measures TLS to the global Name Server or a supplied verified WSS hostname. For comparisons, hold the game role and mode constant and use game-provided metrics when available.

IP Helper exposes TCP peers and local UDP binding information. Optional ETW adds UDP peers and observed network bytes. TCP RTT is reported only when Windows already collects TCP EStats for the connection. UDP game RTT needs an upstream protocol telemetry source. Lost ETW events are counted. The monitor retains connection metadata and no packet payloads.

## Sources

- [R.E.P.O. topology from Photon](https://doc.photonengine.com/fusion/v2/video-tutorials/kill-your-servers), [Fusion regions](https://doc.photonengine.com/fusion/v2/manual/connection-and-matchmaking/regions), and [port numbers](https://doc.photonengine.com/realtime/v5/connection-and-authentication/tcp-and-udp-port-numbers)
- [Windows IP Helper](https://learn.microsoft.com/en-us/windows/win32/iphlp/ip-helper-start-page) and [TCP EStats](https://learn.microsoft.com/en-us/windows/win32/api/tcpestats/ns-tcpestats-tcp_estats_path_rod_v0)
- [RFC 792: ICMP](https://www.rfc-editor.org/rfc/rfc792), [RFC 9293: TCP](https://www.rfc-editor.org/rfc/rfc9293), [RFC 9110: HTTP](https://www.rfc-editor.org/rfc/rfc9110), [RFC 8484: DoH](https://www.rfc-editor.org/rfc/rfc8484)
- [RFC 7567: AQM](https://www.rfc-editor.org/rfc/rfc7567), [Cloudflare Network Quality](https://speed.cloudflare.com/about), [VPN Benchmark](https://dee47.ru/vpn-benchmark/)
