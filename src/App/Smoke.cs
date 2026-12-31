using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Dee47.Benchmark.Desktop;

internal sealed partial class MainWindow
{
    internal async Task SmokeAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<string>();
        var timer = Stopwatch.StartNew();
        var original = settings;
        try
        {
            long firstPaintEstimate = (long)(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
            string[] windowsChecks = await TestWindowsAsync();
            foreach (string language in new[] { "ru", "en" })
            foreach (string theme in new[] { "light", "dark", "system" })
            {
                settings = original with { Language = language, Theme = theme, Updates = false, Tray = false };
                ApplyTheme();
                for (int i = 0; i < PageNames().Length; i++)
                {
                    ShowPage(i);
                    UpdateLayout();
                    await System.Windows.Threading.Dispatcher.Yield();
                    if (page.Children.Count < 2) throw new InvalidOperationException($"Page {i} has no content.");
                    results.Add($"{language}/{theme}/{i}: {PageNames()[i]}");
                    if (i is 0 or 1 or 3 && theme == "dark")
                    {
                        var bitmap = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(this);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var image = File.Create(Path.Combine(directory, $"{language}-{i}.png"));
                        encoder.Save(image);
                    }
                }
            }
            using var self = Process.GetCurrentProcess();
            Data.Write(Path.Combine(directory, "ui.json"), new
            {
                pages = results, elapsedMs = timer.ElapsedMilliseconds,
                workingSetBytes = self.WorkingSet64, privateBytes = self.PrivateMemorySize64,
                uptimeMs = (DateTime.Now - self.StartTime).TotalMilliseconds,
                firstPaintEstimateMs = firstPaintEstimate,
                windowsChecks
            });
        }
        finally { settings = original with { Tray = false }; Exit(); }
    }

    private static async Task<string[]> TestWindowsAsync()
    {
        var checks = new List<string>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        foreach (IPAddress address in Socket.OSSupportsIPv6 ? new[] { IPAddress.Loopback, IPAddress.IPv6Loopback } : [IPAddress.Loopback])
        {
            using var listener = new TcpListener(address, 0);
            listener.Start();
            using var client = new TcpClient(address.AddressFamily);
            var destination = (IPEndPoint)listener.LocalEndpoint;
            await client.ConnectAsync(destination, limit.Token);
            using var accepted = await listener.AcceptTcpClientAsync(limit.Token);
            using var udp = new UdpClient(new IPEndPoint(address, 0));
            var rows = WindowsNetwork.Endpoints(Environment.ProcessId);
            if (!rows.Any(r => r.Remote == destination.ToString() && r.State == "Established"))
                throw new InvalidOperationException($"Windows TCP table did not contain {destination}.");
            if (!rows.Any(r => r.Protocol.StartsWith("UDP", StringComparison.Ordinal) &&
                r.Local == udp.Client.LocalEndPoint!.ToString() && r.Remote == "—"))
                throw new InvalidOperationException($"Windows UDP table did not contain {udp.Client.LocalEndPoint}.");
            checks.Add($"IP Helper table: {address.AddressFamily} TCP peer and UDP binding");
        }
        string routes = await WindowsNetwork.RoutesAsync(limit.Token);
        if (string.IsNullOrWhiteSpace(routes)) throw new InvalidOperationException("Windows route table is empty.");
        checks.Add("Windows route table");
        return checks.ToArray();
    }
}
