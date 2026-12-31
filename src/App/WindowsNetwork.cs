using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace Dee47.Benchmark.Desktop;

internal sealed record ProcessChoice(int Id, string Executable, string Profile, DateTime? Started)
{
    public string Caption => $"{Profile} · {Executable} · PID {Id}".TrimStart(' ', '·');
}
internal sealed record EndpointRow(string Protocol, string Local, string Remote, string State, string? Interface,
    double? TcpRttMs = null, long? Received = null, long? Sent = null);
internal sealed record TrafficPoint(DateTimeOffset Time, double Incoming, double Outgoing);
internal sealed record GameRun(Guid Id, DateTimeOffset Start, DateTimeOffset End, string Game, string Vpn, string Role,
    bool Captured, long BytesIn, long BytesOut, int LostEtwEvents, TrafficPoint[] Traffic, EndpointRow[] Remote);

internal static class WindowsNetwork
{
    private static readonly Dictionary<string, string> Profiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ["REPO"] = "R.E.P.O.", ["R.E.P.O."] = "R.E.P.O.", ["cs2"] = "CS2", ["dota2"] = "Dota 2",
        ["Minecraft.Windows"] = "Minecraft", ["Minecraft"] = "Minecraft", ["MinecraftLauncher"] = "Minecraft",
        ["RobloxPlayerBeta"] = "Roblox", ["VALORANT-Win64-Shipping"] = "Valorant",
        ["FortniteClient-Win64-Shipping"] = "Fortnite", ["GTA5"] = "GTA Online", ["GTA5_Enhanced"] = "GTA Online",
        ["steam"] = "Steam"
    };

    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static ProcessChoice[] Processes()
    {
        var result = new List<ProcessChoice>();
        foreach (Process process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    string name = process.ProcessName;
                    string tag = Profiles.GetValueOrDefault(name, "");
                    if (name is "java" or "javaw" && process.MainWindowTitle.StartsWith("Minecraft", StringComparison.OrdinalIgnoreCase))
                        tag = "Minecraft";
                    DateTime? started = null;
                    try { started = process.StartTime; }
                    catch (Win32Exception) { }
                    result.Add(new(process.Id, name, tag, started));
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
            }
        }
        return result.OrderBy(x => x.Profile.Length == 0).ThenBy(x => x.Executable).ThenBy(x => x.Id).ToArray();
    }

    public static bool HasExited(ProcessChoice choice)
    {
        try
        {
            using var process = Process.GetProcessById(choice.Id);
            return process.HasExited || choice.Started is DateTime started && process.StartTime != started;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return true; }
        catch (Win32Exception) { return false; }
    }

    public static string DescribeNetwork()
    {
        var sections = new List<string>();
        foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            var properties = nic.GetIPProperties();
            sections.Add($"{nic.Name}  [{nic.NetworkInterfaceType} / {nic.OperationalStatus}]\n" +
                $"IPv4/IPv6: {string.Join(", ", properties.UnicastAddresses.Select(a => a.Address + "/" + a.PrefixLength))}\n" +
                $"Gateway: {string.Join(", ", properties.GatewayAddresses.Select(a => a.Address))}\n" +
                $"DNS: {string.Join(", ", properties.DnsAddresses)}\n" +
                $"Link rate: {(nic.Speed >= 0 ? (nic.Speed / 1e6).ToString("0.#") + " Mbit/s" : "—")}");
        }
        return string.Join("\n\n", sections);
    }

    public static async Task<string> RoutesAsync(CancellationToken token)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "route.exe"), "print")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.GetEncoding((int)GetOEMCP())
        }) ?? throw new InvalidOperationException("route.exe did not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync(token);
        Task<string> error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        if (process.ExitCode != 0) throw new InvalidOperationException(await error);
        return await output;
    }

    public static EndpointRow[] Endpoints(int pid)
    {
        var adapters = NetworkInterface.GetAllNetworkInterfaces().SelectMany(nic =>
            nic.GetIPProperties().UnicastAddresses.Select(address => (address.Address, nic.Name)))
            .ToLookup(x => x.Address, x => x.Name);
        var results = new List<EndpointRow>();
        foreach (bool tcp in new[] { true, false })
        foreach (bool v6 in new[] { false, true })
        {
            int family = v6 ? 23 : 2;
            int width = tcp ? v6 ? 56 : 24 : v6 ? 28 : 12;
            byte[] table = ReadTable(tcp, family);
            int count = BinaryPrimitives.ReadInt32LittleEndian(table);
            if (count < 0 || count > (table.Length - 4) / width) throw new InvalidDataException("Invalid Windows endpoint table.");
            for (int i = 0; i < count; i++)
            {
                var row = table.AsSpan(4 + i * width, width);
                if (ReadInt(row, width - 4) != pid) continue;
                int addressOffset = tcp && !v6 ? 4 : 0;
                var local = ReadAddress(row, addressOffset, v6);
                int localPort = ReadPort(row, addressOffset + (v6 ? 20 : 4));
                if (!tcp)
                {
                    results.Add(new(v6 ? "UDP6" : "UDP4", new IPEndPoint(local, localPort).ToString(),
                        "—", "Bound", adapters[local].FirstOrDefault()));
                    continue;
                }
                var remote = ReadAddress(row, v6 ? 24 : 12, v6);
                int remotePort = ReadPort(row, v6 ? 44 : 16);
                var state = (TcpState)ReadInt(row, v6 ? 48 : 0);
                double? rtt = state == TcpState.Established ? ReadExistingRtt(row, v6) : null;
                results.Add(new(v6 ? "TCP6" : "TCP4", new IPEndPoint(local, localPort).ToString(),
                    remotePort == 0 ? "—" : new IPEndPoint(remote, remotePort).ToString(), state.ToString(),
                    adapters[local].FirstOrDefault(), rtt));
            }
        }
        return results.ToArray();
    }

    private static byte[] ReadTable(bool tcp, int family)
    {
        uint Read(IntPtr buffer, ref int length) => tcp
            ? GetExtendedTcpTable(buffer, ref length, false, family, 5, 0)
            : GetExtendedUdpTable(buffer, ref length, false, family, 1, 0);
        int size = 0;
        uint result = Read(IntPtr.Zero, ref size);
        for (int attempt = 0; result == 122 && size is >= 4 and <= 16_777_216 && attempt < 4; attempt++)
        {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                result = Read(buffer, ref size);
                if (result != 0) continue;
                var bytes = new byte[size];
                Marshal.Copy(buffer, bytes, 0, size);
                return bytes;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new Win32Exception((int)result);
    }

    private static double? ReadExistingRtt(ReadOnlySpan<byte> row, bool v6)
    {
        // Read existing EStats collection only. No system or connection setting is changed.
        byte[] key = v6 ? row[..52].ToArray() : row[..20].ToArray();
        byte[] enabled = new byte[1];
        // MIB_TCP6ROW starts with state, unlike MIB_TCP6ROW_OWNER_PID.
        if (v6)
        {
            row[48..52].CopyTo(key);
            row[..48].CopyTo(key.AsSpan(4));
        }
        var stats = new byte[160];
        uint result = v6
            ? GetPerTcp6ConnectionEStats(key, 3, enabled, 0, 1, IntPtr.Zero, 0, 0, stats, 0, (uint)stats.Length)
            : GetPerTcpConnectionEStats(key, 3, enabled, 0, 1, IntPtr.Zero, 0, 0, stats, 0, (uint)stats.Length);
        if (result != 0 || enabled[0] == 0) return null;
        int smoothedMs = ReadInt(stats, 108);
        int observations = ReadInt(stats, 128);
        return observations > 0 && smoothedMs >= 0 ? smoothedMs : null;
    }

    private static int ReadInt(ReadOnlySpan<byte> row, int offset) => BinaryPrimitives.ReadInt32LittleEndian(row[offset..]);
    private static int ReadPort(ReadOnlySpan<byte> row, int offset) => BinaryPrimitives.ReadUInt16BigEndian(row[offset..]);
    private static IPAddress ReadAddress(ReadOnlySpan<byte> row, int offset, bool v6) => v6
        ? new IPAddress(row.Slice(offset, 16), BinaryPrimitives.ReadUInt32LittleEndian(row[(offset + 16)..]))
        : new IPAddress(row.Slice(offset, 4));

    [DllImport("kernel32.dll")] private static extern uint GetOEMCP();
    [DllImport("iphlpapi.dll")] private static extern uint GetExtendedTcpTable(IntPtr buffer, ref int size,
        [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll")] private static extern uint GetExtendedUdpTable(IntPtr buffer, ref int size,
        [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);
    [DllImport("iphlpapi.dll")] private static extern uint GetPerTcpConnectionEStats(byte[] row, int type,
        [Out] byte[] rw, uint rwVersion, uint rwSize, IntPtr ros, uint rosVersion, uint rosSize,
        [Out] byte[] rod, uint rodVersion, uint rodSize);
    [DllImport("iphlpapi.dll")] private static extern uint GetPerTcp6ConnectionEStats(byte[] row, int type,
        [Out] byte[] rw, uint rwVersion, uint rwSize, IntPtr ros, uint rosVersion, uint rosSize,
        [Out] byte[] rod, uint rodVersion, uint rodSize);
}

internal sealed class TrafficSession : IDisposable
{
    private readonly TraceEventSession session;
    private readonly object gate = new();
    private readonly Dictionary<(string Protocol, string Local, string Remote), (long Read, long Written)> flows = new();
    private readonly int pid;
    private long incoming;
    private long outgoing;
    private readonly Task worker;

    public TrafficSession(int pid)
    {
        this.pid = pid;
        session = new TraceEventSession($"dee47-network-{Guid.NewGuid():N}") { StopOnDispose = true };
        try
        {
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            var kernel = session.Source.Kernel;
            kernel.TcpIpSend += e => Count(e.ProcessID, "TCP4", e.saddr, e.sport, e.daddr, e.dport, e.size, false);
            kernel.TcpIpRecv += e => Count(e.ProcessID, "TCP4", e.daddr, e.dport, e.saddr, e.sport, e.size, true);
            kernel.TcpIpSendIPV6 += e => Count(e.ProcessID, "TCP6", e.saddr, e.sport, e.daddr, e.dport, e.size, false);
            kernel.TcpIpRecvIPV6 += e => Count(e.ProcessID, "TCP6", e.daddr, e.dport, e.saddr, e.sport, e.size, true);
            kernel.UdpIpSend += e => Count(e.ProcessID, "UDP4", e.saddr, e.sport, e.daddr, e.dport, e.size, false);
            kernel.UdpIpRecv += e => Count(e.ProcessID, "UDP4", e.daddr, e.dport, e.saddr, e.sport, e.size, true);
            kernel.UdpIpSendIPV6 += e => Count(e.ProcessID, "UDP6", e.saddr, e.sport, e.daddr, e.dport, e.size, false);
            kernel.UdpIpRecvIPV6 += e => Count(e.ProcessID, "UDP6", e.daddr, e.dport, e.saddr, e.sport, e.size, true);
            worker = Task.Factory.StartNew(() => session.Source.Process(), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private void Count(int process, string protocol, IPAddress local, int localPort, IPAddress remote,
        int remotePort, int bytes, bool inbound)
    {
        if (process != pid || bytes <= 0) return;
        var key = (protocol, new IPEndPoint(local, localPort).ToString(), new IPEndPoint(remote, remotePort).ToString());
        lock (gate)
        {
            if (inbound) incoming += bytes;
            else outgoing += bytes;
            if (flows.Count >= 1024 && !flows.ContainsKey(key)) return;
            var count = flows.GetValueOrDefault(key);
            flows[key] = inbound ? (count.Read + bytes, count.Written) : (count.Read, count.Written + bytes);
        }
    }

    public (long In, long Out, int Lost, EndpointRow[] Flows) Snapshot()
    {
        if (worker.IsFaulted) throw new InvalidOperationException("ETW capture stopped.", worker.Exception);
        lock (gate)
        {
            return (incoming, outgoing, session.EventsLost, flows.Select(x => new EndpointRow(
                x.Key.Protocol, x.Key.Local, x.Key.Remote, "ETW", null, null, x.Value.Read, x.Value.Written))
                .OrderByDescending(x => x.Received + x.Sent).ToArray());
        }
    }

    public void Dispose()
    {
        session.Dispose();
        try { worker.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
    }
}
