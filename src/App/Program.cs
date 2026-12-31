global using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Windows;
using Velopack;

namespace Dee47.Benchmark.Desktop;

internal static class Program
{
    internal static string Version => (Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0").Split('+')[0];
    internal const string Repository = "https://github.com/dima47ulanov-hash/dee47-network-benchmark";
    internal static string[] RestartArguments { get; private set; } = [];

    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string? smoke = args.Length == 2 && args[0] == "--smoke" ? Path.GetFullPath(args[1]) : null;
        if (smoke is not null) Data.Folder = Path.Combine(smoke, "isolated-data");
        int dataArgument = Array.IndexOf(args, "--data-dir");
        if (smoke is null && dataArgument >= 0)
        {
            if (dataArgument + 1 >= args.Length || !Path.IsPathFullyQualified(args[dataArgument + 1]))
            {
                MessageBox.Show("--data-dir requires an absolute path.");
                return;
            }
            Data.Folder = Path.GetFullPath(args[dataArgument + 1]);
            RestartArguments = ["--data-dir", Data.Folder];
        }
        string storageHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Data.Folder).ToUpperInvariant())));
        using var singleInstance = new Mutex(false, $"Local\\dee47.NetworkBenchmark.{Environment.UserName}.{storageHash}");
        bool owned;
        try { owned = singleInstance.WaitOne(args.Contains("--telemetry") ? 5000 : 100); }
        catch (AbandonedMutexException) { owned = true; }
        if (!owned)
        {
            MessageBox.Show("dee47 Network Benchmark is already running. Check the system tray.");
            return;
        }
        try
        {
            var app = new Application();
            var window = new MainWindow(args.Contains("--telemetry"), smoke is not null);
            if (smoke is not null) window.Loaded += async (_, _) =>
            {
                try { await window.SmokeAsync(smoke); }
                catch (Exception e)
                {
                    File.WriteAllText(Path.Combine(smoke, "error.txt"), e.ToString());
                    app.Shutdown(1);
                }
            };
            app.Run(window);
        }
        finally { singleInstance.ReleaseMutex(); }
    }

    internal static void Open(string target) => Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
}

internal sealed record Settings(string Language = "", string Theme = "system", bool Tray = true,
    string Channel = "stable", bool Updates = true, DateTimeOffset DeferUntil = default);
