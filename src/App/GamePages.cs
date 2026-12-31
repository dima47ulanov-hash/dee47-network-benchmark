using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;

namespace Dee47.Benchmark.Desktop;

internal sealed partial class MainWindow
{
    private TrafficSession? traffic;
    private ProcessChoice? trackedProcess;
    private DateTimeOffset gameStarted;
    private string gameVpn = "";
    private string gameRole = "";
    private long previousIn;
    private long previousOut;
    private int lostEtw;
    private DateTimeOffset previousTick;
    private bool ticking;
    private readonly List<TrafficPoint> trafficPoints = [];
    private readonly Dictionary<(string Protocol, string Local, string Remote), EndpointRow> discoveredEndpoints = [];
    private DataGrid? gameGrid;
    private Chart? gameChart;
    private TextBlock? gameStatus;
    private TextBlock? overlayText;
    private GameRun? lastGame;

    private void MonitorPage(bool photon)
    {
        if (photon)
        {
            Paragraph(L("R.E.P.O. определяется по имени процесса. Сессия сохраняет наблюдаемые IP и порты. Регион Photon показывается только после положительной проверки подписанного каталога разработчика или данных игры. Для этой сборки такого источника нет.",
                "R.E.P.O. is detected by process name. Sessions record observed IPs and ports. A Photon region requires positive verification from developer-published data or game telemetry. No such source is configured in this build."));
            page.Children.Add(RowOf(Link(L("Регионы Photon", "Photon regions"), "https://doc.photonengine.com/realtime/current/connection-and-authentication/regions"),
                Link(L("Документация портов Photon", "Photon ports"), "https://doc.photonengine.com/realtime/current/connection-and-authentication/tcp-and-udp-port-numbers")));
        }
        else Paragraph(L("IP Helper показывает сокеты процесса. ETW добавляет удалённые UDP-адреса и счётчики наблюдаемого трафика. RTT Windows доступен для TCP-соединений, у которых ОС уже собирает EStats.",
            "IP Helper reports process sockets. ETW adds UDP peers and observed traffic counters. Windows TCP RTT is available where the OS already collects EStats."));
        var processes = Choice(Array.Empty<ProcessChoice>(), -1, 320);
        processes.DisplayMemberPath = nameof(ProcessChoice.Caption);
        void Refresh()
        {
            int? selectedPid = (processes.SelectedItem as ProcessChoice)?.Id;
            var choices = WindowsNetwork.Processes();
            if (photon) choices = choices.Where(p => p.Profile == "R.E.P.O.").ToArray();
            processes.ItemsSource = choices;
            processes.SelectedItem = choices.FirstOrDefault(x => x.Id == selectedPid) ?? choices.FirstOrDefault();
        }
        Refresh();
        var vpn = Entry(L("Без VPN", "Without VPN"), 150, 100);
        var role = Choice(new[] { L("Игрок", "Player"), L("Хост", "Host") }, 0, 110);
        var etw = Check(L("Собирать трафик ETW", "Collect ETW traffic"), WindowsNetwork.IsElevated());
        page.Children.Add(RowOf(Field(L("Процесс", "Process"), processes), Field("VPN", vpn), Field(L("Роль", "Role"), role),
            Button(L("Обновить список", "Refresh list"), Refresh)));
        page.Children.Add(RowOf(etw, Button(L("Начать сессию", "Start session"), () =>
        {
            if (processes.SelectedItem is not ProcessChoice choice)
                throw new InvalidOperationException(L("Выберите запущенный процесс.", "Select a running process."));
            if (vpn.Text.Trim().Length == 0) throw new ArgumentException(L("Введите название VPN.", "Enter a VPN label."));
            StartMonitor(choice, vpn.Text.Trim(), role.SelectedIndex == 1 ? "host" : "player", etw.IsChecked == true);
        }, true), Button(L("Завершить и сохранить", "End and save"), StopMonitor),
            Button(L("Компактное окно", "Compact overlay"), ShowOverlay)));
        if (!WindowsNetwork.IsElevated()) page.Children.Add(RowOf(Button(L("Перезапустить с правами для ETW", "Restart with ETW permissions"), () =>
        {
            if (trackedProcess is not null || active is not null)
                throw new InvalidOperationException(L("Завершите текущий тест или сессию.", "End the current test or session."));
            if (MessageBox.Show(L("Windows запросит повышение прав для захвата сетевых событий ETW. Перезапустить приложение?",
                "Windows will request elevation to collect network ETW events. Restart the application?"),
                Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            start.ArgumentList.Add("--telemetry");
            foreach (string argument in Program.RestartArguments) start.ArgumentList.Add(argument);
            Process.Start(start);
            Exit();
        })));

        gameStatus = Text("", 14, "Muted");
        page.Children.Add(gameStatus);
        gameGrid = Table(200, (L("Протокол", "Protocol"), "Protocol"), (L("Локальный", "Local"), "Local"),
            (L("Удалённый", "Remote"), "Remote"), (L("Состояние", "State"), "State"),
            (L("Интерфейс", "Interface"), "Interface"), ("TCP RTT ms", "TcpRttMs"),
            (L("Получено, Б", "Received, B"), "Received"), (L("Отправлено, Б", "Sent, B"), "Sent"));
        page.Children.Add(gameGrid);
        gameChart = NewChart("KiB/s");
        gameChart.Labels = [L("Входящий", "Incoming"), L("Исходящий", "Outgoing")];
        page.Children.Add(gameChart);
        RenderMonitor();
        if (photon) PhotonTest();
    }

    private void PhotonTest()
    {
        Subheading(L("Проверка доступа к инфраструктуре Photon", "Photon infrastructure reachability"));
        Paragraph(L("Проверка TLS на документированном WSS-порту. Можно указать имя регионального узла из официального списка, доступного вашему Photon AppId. Результат относится к TLS, игровой RTT и регион текущей сессии из него не определяются.",
            "TLS reachability on Photon’s documented WSS port. You can enter a regional hostname from the official list available to your Photon AppId. This measures TLS and cannot establish the game RTT or the region of the current session."));
        var host = Entry("ns.photonengine.io", 246);
        var report = Output("", 94);
        page.Children.Add(RowOf(Field(L("Подтверждённое имя узла", "Verified host name"), host), AsyncButton(L("Проверить TLS 443", "Test TLS 443"), async () =>
        {
            string targetName = host.Text.Trim().TrimEnd('.');
            if (!targetName.EndsWith(".photonengine.io", StringComparison.OrdinalIgnoreCase) &&
                !targetName.EndsWith(".exitgames.com", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(L("Для другого подтверждённого адреса используйте диагностику сети.",
                    "Use Network diagnostics for another verified address."));
            var target = new Target("photon-reachability", "photon", targetName, targetName, Method.Tls, 443);
            await RunJobAsync(async stop =>
            {
                var run = await new Runner(probes).RunAsync([target], new ProbeOptions(4, 2500, 500, 1),
                    "Photon TLS reachability", null, stop);
                if (run.Series.FirstOrDefault() is { } series)
                {
                    report.Text = $"{targetName}:443 · TLS\n" + string.Join("\n", series.Samples.Select(s => $"{Number(s.Ms)} ms · {s.Detail}"));
                }
            });
        }, true)));
        page.Children.Add(report);
    }

    private void StartMonitor(ProcessChoice choice, string vpn, string role, bool capture)
    {
        if (trackedProcess is not null) throw new InvalidOperationException(L("Уже идёт сессия.", "A session is already running."));
        if (WindowsNetwork.HasExited(choice)) throw new InvalidOperationException(L("Процесс завершился.", "The process exited."));
        if (capture && !WindowsNetwork.IsElevated()) throw new UnauthorizedAccessException(
            L("Откройте сеанс с правами ETW или снимите флажок ETW.", "Restart with ETW permissions or clear the ETW option."));
        if (capture) traffic = new(choice.Id);
        trackedProcess = choice;
        gameStarted = previousTick = DateTimeOffset.UtcNow;
        gameVpn = vpn;
        gameRole = role;
        previousIn = previousOut = 0;
        lostEtw = 0;
        trafficPoints.Clear();
        discoveredEndpoints.Clear();
        monitorTimer.Start();
        SetStatus(L($"Мониторинг PID {choice.Id} запущен.", $"Monitoring PID {choice.Id}."));
        RenderMonitor();
    }

    private async Task TickMonitorAsync()
    {
        if (ticking || trackedProcess is not { } choice) return;
        ticking = true;
        try
        {
            if (WindowsNetwork.HasExited(choice)) { StopMonitor(); return; }
            var endpoints = await Task.Run(() => WindowsNetwork.Endpoints(choice.Id));
            if (trackedProcess != choice) return;
            Remember(endpoints);
            if (traffic is { } capture)
            {
                var snapshot = capture.Snapshot();
                lostEtw = snapshot.Lost;
                var now = DateTimeOffset.UtcNow;
                double seconds = Math.Max(0.01, (now - previousTick).TotalSeconds);
                if (trafficPoints.Count == 3600) trafficPoints.RemoveAt(0);
                trafficPoints.Add(new(now, (snapshot.In - previousIn) / seconds / 1024, (snapshot.Out - previousOut) / seconds / 1024));
                previousIn = snapshot.In;
                previousOut = snapshot.Out;
                previousTick = now;
                Remember(snapshot.Flows);
            }
            RenderMonitor();
        }
        catch (Exception e) when (e is IOException or Win32Exception or InvalidOperationException)
        {
            SetStatus(e.Message);
            StopMonitor();
        }
        finally { ticking = false; }
    }

    private void Remember(IEnumerable<EndpointRow> rows)
    {
        foreach (var row in rows)
        {
            var key = (row.Protocol, row.Local, row.Remote);
            if (discoveredEndpoints.TryGetValue(key, out var existing))
                discoveredEndpoints[key] = row with
                {
                    Interface = row.Interface ?? existing.Interface, TcpRttMs = row.TcpRttMs ?? existing.TcpRttMs,
                    State = row.State == "ETW" ? existing.State : row.State,
                    Received = row.Received ?? existing.Received, Sent = row.Sent ?? existing.Sent
                };
            else if (discoveredEndpoints.Count < 2048) discoveredEndpoints[key] = row;
        }
    }

    private void StopMonitor()
    {
        monitorTimer.Stop();
        if (trackedProcess is not { } choice) return;
        trackedProcess = null;
        bool captured = traffic is not null;
        try
        {
            if (traffic is { } capture)
            {
                var final = capture.Snapshot();
                previousIn = final.In;
                previousOut = final.Out;
                lostEtw = final.Lost;
                Remember(final.Flows);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { SetStatus(e.Message); }
        finally { traffic?.Dispose(); traffic = null; }
        lastGame = new(Guid.NewGuid(), gameStarted, DateTimeOffset.UtcNow,
            choice.Profile.Length == 0 ? choice.Executable : choice.Profile, gameVpn, gameRole, captured,
            previousIn, previousOut, lostEtw, trafficPoints.ToArray(), discoveredEndpoints.Values.ToArray());
        try
        {
            var all = gameRuns.Prepend(lastGame).ToArray();
            Data.Write(gamesPath, all);
            gameRuns.Insert(0, lastGame);
            SetStatus(L("Игровая сессия сохранена.", "Game session saved."));
        }
        catch (IOException e) { SetStatus(e.Message); }
        RenderMonitor();
    }

    private void RenderMonitor()
    {
        string caption = trackedProcess is { } process ? process.Caption :
            lastGame is { } last ? last.Game : L("Нет активной сессии", "No active session");
        var samples = trafficPoints.TakeLast(150).ToArray();
        string summary = (traffic is not null || lastGame?.Captured == true) && samples.Length != 0
            ? $"{caption}\n↓ {Number(samples[^1].Incoming)} KiB/s   ↑ {Number(samples[^1].Outgoing)} KiB/s · " +
                L($"пропущено ETW-событий: {lostEtw}", $"ETW events lost: {lostEtw}")
            : caption + "\n" + L("Трафик: нет данных ETW", "Traffic: no ETW data");
        if (currentPage is 3 or 4)
        {
            if (gameStatus is not null) gameStatus.Text = summary;
            if (gameGrid is not null)
                gameGrid.ItemsSource = discoveredEndpoints.Values.OrderByDescending(row => row.Received.GetValueOrDefault() + row.Sent.GetValueOrDefault())
                    .ThenBy(row => row.Remote).ToArray();
            gameChart?.Set(samples.Select(x => (double?)x.Incoming).ToArray(), samples.Select(x => (double?)x.Outgoing).ToArray());
        }
        if (overlayText is not null) overlayText.Text = summary;
    }

    private void ShowOverlay()
    {
        if (overlay is not null) { overlay.Activate(); return; }
        overlayText = new TextBlock { Foreground = (System.Windows.Media.Brush)FindResource("Ink"),
            Margin = new(12), TextWrapping = TextWrapping.Wrap, FontSize = 14 };
        overlay = new Window
        {
            Title = "dee47 · " + L("Монитор", "Monitor"), Width = 305, Height = 126, ResizeMode = ResizeMode.NoResize,
            Topmost = true, ShowInTaskbar = false, Content = overlayText,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = (System.Windows.Media.Brush)FindResource("Panel")
        };
        overlay.Closed += (_, _) => { overlay = null; overlayText = null; };
        RenderMonitor();
        overlay.Show();
    }
}
