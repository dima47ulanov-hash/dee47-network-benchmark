using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace Dee47.Benchmark;

public sealed class Probes : IDisposable
{
    private readonly HttpClient http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        MaxConnectionsPerServer = 8
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public async Task<Sample> MeasureAsync(Target target, ProbeOptions options, CancellationToken token)
    {
        var time = DateTimeOffset.UtcNow;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(options.TimeoutMs);
        CancellationToken stop = timeout.Token;
        try
        {
            if (target.Method is Method.HttpGet or Method.HttpHead)
            {
                if (options.Family != AddressMode.System)
                    return new(time, null, "http_system_route_only");
                using var request = new HttpRequestMessage(target.Method == Method.HttpGet ? HttpMethod.Get : HttpMethod.Head,
                    ParseHttpUri(target.Endpoint));
                request.Headers.CacheControl = new() { NoCache = true };
                request.Headers.UserAgent.ParseAdd("dee47-network-benchmark");
                var watch = Stopwatch.StartNew();
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
                int status = (int)response.StatusCode;
                return new(time, status is >= 200 and < 400 ? watch.Elapsed.TotalMilliseconds : null, $"HTTP {status}");
            }

            var resolution = Stopwatch.StartNew();
            IPAddress[] addresses = await ResolveAsync(target.Endpoint, options.Family, stop);
            if (target.Method == Method.Dns)
                return new(time, resolution.Elapsed.TotalMilliseconds, string.Join(", ", addresses.Select(a => a.ToString())));

            IPAddress address = addresses[0];
            int port = target.Port is > 0 and <= 65535 ? target.Port : 443;
            switch (target.Method)
            {
                case Method.Icmp:
                    using (var ping = new Ping())
                    {
                        stop.ThrowIfCancellationRequested();
                        // Let the ICMP API observe the reply deadline after the packet is sent.
                        var remaining = Math.Max(1, options.TimeoutMs - resolution.ElapsedMilliseconds);
                        var reply = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(remaining),
                            new byte[32], new PingOptions(64, false), token);
                        return new(time, reply.Status == IPStatus.Success ? reply.RoundtripTime : null,
                            reply.Status == IPStatus.Success ? address.ToString() : reply.Status.ToString(),
                            reply.Status == IPStatus.TimedOut);
                    }
                case Method.Tcp:
                case Method.Tls:
                    using (var socket = new TcpClient(address.AddressFamily))
                    {
                        var watch = Stopwatch.StartNew();
                        await socket.ConnectAsync(address, port, stop);
                        if (target.Method == Method.Tcp) return new(time, watch.Elapsed.TotalMilliseconds, address.ToString());
                        using var stream = new SslStream(socket.GetStream());
                        watch.Restart();
                        await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                        {
                            TargetHost = target.Endpoint
                        }, stop);
                        return new(time, watch.Elapsed.TotalMilliseconds, $"{address} / {stream.SslProtocol}");
                    }
                case Method.UdpEcho:
                    if (target.Port is < 1 or > 65535 || !IsUnicast(address) || target.Category != "approved-echo")
                        return new(time, null, "udp_requires_approved_echo");
                    using (var udp = new UdpClient(address.AddressFamily))
                    {
                        udp.Connect(address, port);
                        byte[] payload = RandomNumberGenerator.GetBytes(24);
                        var watch = Stopwatch.StartNew();
                        await udp.SendAsync(payload, stop);
                        try
                        {
                            while (true)
                            {
                                var datagram = await udp.ReceiveAsync(stop);
                                if (datagram.Buffer.AsSpan().SequenceEqual(payload))
                                    return new(time, watch.Elapsed.TotalMilliseconds, address.ToString());
                            }
                        }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested)
                        {
                            return new(time, null, "timeout", true);
                        }
                    }
                default: throw new ArgumentException("Unknown measurement method.");
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(time, null, "timeout");
        }
        catch (Exception e) when (e is SocketException or HttpRequestException or PingException or IOException
            or System.Security.Authentication.AuthenticationException or ArgumentException or FormatException)
        {
            if (token.IsCancellationRequested) token.ThrowIfCancellationRequested();
            return new(time, null, e is SocketException socket ? socket.SocketErrorCode.ToString() : e.GetType().Name);
        }
    }

    public static bool IsUnicast(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return !ip.IsIPv6Multicast && !ip.Equals(IPAddress.IPv6Any);
        byte[] bytes = ip.GetAddressBytes();
        return bytes[0] is > 0 and < 224 && bytes[3] != 255;
    }

    public static Uri ParseHttpUri(string value)
    {
        var uri = new Uri(value, UriKind.Absolute);
        if (uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0)
            throw new ArgumentException("Use an HTTP(S) URL without credentials.");
        return uri;
    }

    public static async Task<IPAddress[]> ResolveAsync(string host, AddressMode mode, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(host) || Uri.CheckHostName(host) == UriHostNameType.Unknown)
            throw new ArgumentException("Enter a host name or IP address.");
        var family = mode switch
        {
            AddressMode.IPv4 => AddressFamily.InterNetwork,
            AddressMode.IPv6 => AddressFamily.InterNetworkV6,
            _ => AddressFamily.Unspecified
        };
        IPAddress[] addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
            ? family == AddressFamily.Unspecified || family == literal.AddressFamily ? [literal] : []
            : await Dns.GetHostAddressesAsync(host, family, token);
        if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
        return addresses;
    }

    public async Task TraceAsync(string host, AddressMode family, int hops, int timeout, Action<Hop> progress,
        CancellationToken token)
    {
        if (hops is < 1 or > 30 || timeout is < 100 or > 5000) throw new ArgumentOutOfRangeException(nameof(hops));
        using var dnsTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        dnsTimeout.CancelAfter(timeout);
        var address = (await ResolveAsync(host, family, dnsTimeout.Token))[0];
        if (address.AddressFamily != AddressFamily.InterNetwork)
            throw new NotSupportedException("Windows PingOptions TTL applies to IPv4 in this traceroute.");
        using var ping = new Ping();
        for (int ttl = 1; ttl <= hops; ttl++)
        {
            var reply = await ping.SendPingAsync(address, TimeSpan.FromMilliseconds(timeout),
                new byte[32], new PingOptions(ttl, false), token);
            bool responded = reply.Status is IPStatus.Success or IPStatus.TtlExpired or IPStatus.TtlReassemblyTimeExceeded;
            progress(new(ttl, responded ? reply.Address.ToString() : null,
                reply.Status == IPStatus.Success ? reply.RoundtripTime : null, reply.Status.ToString()));
            if (reply.Status == IPStatus.Success) break;
            await Task.Delay(250, token);
        }
    }

    public void Dispose() => http.Dispose();
}

public sealed record Hop(int Ttl, string? Address, long? DestinationRttMs, string Status);
