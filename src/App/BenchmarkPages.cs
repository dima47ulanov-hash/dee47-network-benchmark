using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace Dee47.Benchmark.Desktop;

internal sealed partial class MainWindow
{
    private sealed record ResultRow(string Name, string Endpoint, string Method, string Source, int Attempts,
        double? Min, double? Mean, double? Median, double? Max, double? P95, double? P99, double? Jitter,
        double? Failure, double? EchoMiss, string Detail, Target Target);

    private Target[] LoadCatalog(string name)
    {
        string local = Path.Combine(Data.Folder, "catalog", name);
        string shared = Path.Combine(AppContext.BaseDirectory, "catalog", name);
        try { return (Data.Read<Target[]>(local) ?? Data.Read<Target[]>(shared) ?? []).Where(t => t is not null).ToArray(); }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException)
        {
            SetStatus(L("Ошибка чтения каталога: ", "Catalog could not be read: ") + e.Message);
            return [];
        }
    }

    private void ServiceTests(bool geography)
    {
        Paragraph(geography
            ? L("Локации указаны операторами или взяты из каталога VPN Benchmark. Подпись города и ответ HTTPS сами по себе не подтверждают маршрут и отсутствие CDN.",
                "Locations are published by operators or listed in the VPN Benchmark catalog. A city label and HTTPS response alone cannot establish the route or rule out a CDN.")
            : L("Выберите ресурсы. HTTP измеряет время до заголовков ответа через системный прокси. DNS измеряет ответ резолвера Windows, с учётом кэша.",
                "Choose endpoints. HTTP measures time to response headers using the system proxy. DNS measures the Windows resolver response, including cache hits."));
        string filename = geography ? "geography.json" : "services.json";
        var catalog = LoadCatalog(filename);
        var label = Entry(L("Без VPN", "Without VPN"), 165, 100);
        var count = Entry("5", 63, 3);
        var timeout = Entry("2500", 73, 5);
        var interval = Entry("500", 73, 5);
        var parallel = Entry("4", 59, 2);
        var family = Choice(Enum.GetValues<AddressMode>(), 0, 94);
        var filter = Entry("", 165, 100);
        var category = Choice(new[] { L("Все категории", "All categories") }
            .Concat(catalog.Select(x => x.Category).Distinct().Order().Select(Category)).ToArray(), 0, 165);
        page.Children.Add(RowOf(Field(L("Подключение", "Connection"), label), Field(L("Запросы", "Requests"), count),
            Field(L("Таймаут, мс", "Timeout, ms"), timeout), Field(L("Интервал, мс", "Interval, ms"), interval),
            Field(L("Параллельно", "Workers"), parallel), Field("IP", family)));
        var chart = NewChart("ms");
        var selected = catalog.Where(t => t.Quick && !t.Disabled).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var list = new StackPanel();
        var chooser = new ScrollViewer { Content = list, Height = 115, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new(0, 0, 0, 4) };
        Target[] Visible() => catalog.Where(t =>
                (category.SelectedIndex == 0 || Category(t.Category) == (string?)category.SelectedItem) &&
                $"{DisplayName(t)} {t.Endpoint}".Contains(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        void Refresh()
        {
            list.Children.Clear();
            foreach (Target target in Visible())
            {
                var item = Check($"{DisplayName(target)} · {target.Method} · {target.Endpoint}" +
                    (target.Disabled ? L(" · нет проверенной точки", " · no verified endpoint") :
                        target.Anycast ? " · CDN / Anycast" : ""), selected.Contains(target.Id));
                item.IsEnabled = !target.Disabled;
                item.ToolTip = target.Source;
                item.Checked += (_, _) => selected.Add(target.Id);
                item.Unchecked += (_, _) => selected.Remove(target.Id);
                list.Children.Add(item);
            }
        }
        filter.TextChanged += (_, _) => Refresh();
        category.SelectionChanged += (_, _) => Refresh();
        page.Children.Add(RowOf(Field(L("Фильтр", "Filter"), filter), Field(L("Категория", "Category"), category),
            Button(L("Выбрать видимые", "Select visible"), () =>
            {
                foreach (var target in Visible().Where(t => !t.Disabled)) selected.Add(target.Id);
                Refresh();
            }), Button(L("Снять выбор", "Clear selection"), () => { selected.Clear(); Refresh(); })));
        page.Children.Add(chooser);
        Refresh();

        var grid = ResultsTable();
        var live = new Dictionary<Target, List<Sample>>();
        string? activeTarget = null;
        void SelectChart()
        {
            if (grid.SelectedItem is ResultRow row)
            {
                activeTarget = row.Target.Id;
                if (live.TryGetValue(row.Target, out var values))
                {
                    chart.Labels = [row.Name];
                    chart.Set(values.Select(x => x.Ms).ToArray());
                }
            }
        }
        grid.SelectionChanged += (_, _) => SelectChart();
        var start = AsyncButton(L("Запустить", "Start"), async () =>
        {
            var options = ReadOptions(count, timeout, interval, parallel, family);
            var targets = catalog.Where(t => selected.Contains(t.Id) && !t.Disabled).ToArray();
            if (label.Text.Trim().Length == 0) throw new ArgumentException(L("Введите название подключения.", "Enter a connection label."));
            if (options.Family != AddressMode.System && targets.Any(t => t.Method is Method.HttpHead or Method.HttpGet))
                throw new ArgumentException(L("Для HTTP выберите системный маршрут.", "Select System IP routing for HTTP."));
            live.Clear();
            grid.ItemsSource = null;
            chart.Set([]);
            activeTarget = null;
            await RunJobAsync(async stop =>
            {
                var run = await new Runner(probes).RunAsync(targets, options, label.Text, (target, sample) =>
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (!live.TryGetValue(target, out var samples)) live[target] = samples = [];
                        samples.Add(sample);
                        grid.ItemsSource = live.Select(pair => Result(new(pair.Key, pair.Value.ToArray()))).ToArray();
                        var row = grid.Items.Cast<ResultRow>().FirstOrDefault(r => r.Target.Id == activeTarget) ??
                            grid.Items.Cast<ResultRow>().FirstOrDefault();
                        grid.SelectedItem = row;
                        SetStatus($"{DisplayName(target)} · {samples.Count}/{options.Count}");
                    }), stop);
                SaveRun(run);
            });
        }, true);
        page.Children.Add(RowOf(start, Button(L("Остановить", "Stop"), () => active?.Cancel()),
            Button(L("Открыть файл каталога", "Open catalog file"), () =>
            {
                string local = Path.Combine(Data.Folder, "catalog", filename);
                if (!File.Exists(local)) Data.WriteBytes(local, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "catalog", filename)));
                Program.Open(local);
            }), Button(L("Перечитать каталог", "Reload catalog"), () => ShowPage(geography ? 2 : 1)),
            Button(L("Источник выбранной точки", "Selected endpoint source"), () =>
            {
                if (grid.SelectedItem is ResultRow row && Uri.TryCreate(row.Source, UriKind.Absolute, out var uri)
                    && uri.Scheme == "https") Program.Open(uri.AbsoluteUri);
            })));
        page.Children.Add(grid);
        page.Children.Add(chart);
    }

    private string Category(string value) => value switch
    {
        "ai" => L("ИИ и разработка", "AI and development"), "finance" => L("Государство и финансы", "Government and finance"),
        "games" => L("Игровые сервисы", "Gaming services"), "geo" => L("География", "Geography"),
        "media" => L("Видео и музыка", "Video and music"), "network" => L("Инфраструктура", "Infrastructure"),
        "search" => L("Поиск", "Search"), "shops" => L("Маркетплейсы", "Marketplaces"),
        "social" => L("Соцсети и мессенджеры", "Social and messaging"), "own" => "dee47",
        _ => value
    };

    private DataGrid ResultsTable() => Table(195, (L("Ресурс", "Endpoint"), "Name"), ("URL / Host", "Endpoint"),
        (L("Метод", "Method"), "Method"), ("n", "Attempts"), ("Min", "Min"), ("Mean", "Mean"),
        ("P50", "Median"), ("Max", "Max"), ("P95", "P95"), ("P99", "P99"),
        (L("Джиттер", "Jitter"), "Jitter"), (L("Ошибки %", "Failures %"), "Failure"),
        (L("Нет эха %", "Echo misses %"), "EchoMiss"), (L("Последний ответ", "Last result"), "Detail"));

    private ResultRow Result(Series series)
    {
        Metrics m = Metrics.From(series);
        return new(DisplayName(series.Target), series.Target.Endpoint, series.Target.Method.ToString(), series.Target.Source ?? "",
            m.Attempts, m.Min, m.Mean, m.Median, m.Max, m.P95, m.P99, m.Jitter, m.FailurePercent, m.EchoMissPercent,
            series.Samples.LastOrDefault()?.Detail ?? "", series.Target);
    }

    private static ProbeOptions ReadOptions(TextBox count, TextBox timeout, TextBox interval, TextBox parallel, ComboBox family)
    {
        var options = new ProbeOptions(int.Parse(count.Text), int.Parse(timeout.Text), int.Parse(interval.Text),
            int.Parse(parallel.Text), (AddressMode)family.SelectedItem);
        options.Validate();
        return options;
    }

    private async Task RunJobAsync(Func<CancellationToken, Task> work)
    {
        if (active is not null) throw new InvalidOperationException(L("Сначала завершите текущую диагностику.", "A diagnostic is already running."));
        using var stop = new CancellationTokenSource();
        active = stop;
        try { await work(stop.Token); }
        finally { active = null; }
    }

    private void SaveRun(Run run)
    {
        if (run.Series.Length == 0)
        {
            SetStatus(L("Тест не вернул завершённых измерений.", "No completed measurements."));
            return;
        }
        var merged = Data.MergeRuns(runs, [run]);
        Data.Write(Path.Combine(Data.Folder, "history.json"), merged);
        runs.Clear();
        runs.AddRange(merged);
        SetStatus(L($"Сохранён тест «{run.Connection}», ресурсов: {run.Series.Length}.",
            $"Saved “{run.Connection}”, {run.Series.Length} endpoints."));
    }

    private void Diagnostics()
    {
        Paragraph(L("Маршруты, адаптеры и DNS показывает Windows. Прямые ICMP, TCP, TLS и UDP следуют маршруту ОС; HTTP и тест скорости учитывают системный HTTP-прокси.",
            "Windows reports routes, adapters and DNS. ICMP, TCP, TLS and UDP use the OS route. HTTP and throughput use the system HTTP proxy."));
        var output = Output("", 340);
        var destination = Entry("dee47.ru", 200);
        var connectionName = Entry(L("Без VPN", "Without VPN"), 145, 100);
        var port = Entry("443", 62, 5);
        var count = Entry("5", 59, 3);
        var timeout = Entry("2500", 72, 5);
        var interval = Entry("500", 72, 5);
        var parallel = Entry("1", 50, 2);
        var methods = Choice(Enum.GetValues<Method>(), 0, 110);
        var family = Choice(Enum.GetValues<AddressMode>(), 0, 97);
        var echo = Check(L("Я уполномочен тестировать этот UDP echo-сервер", "I am authorized to use this UDP echo endpoint"));
        page.Children.Add(RowOf(Field(L("Хост / URL", "Host / URL"), destination), Field(L("Подключение", "Connection"), connectionName),
            Field(L("Порт", "Port"), port), Field(L("Метод", "Method"), methods), Field("IP", family)));
        page.Children.Add(RowOf(Field(L("Запросы", "Requests"), count), Field(L("Таймаут, мс", "Timeout, ms"), timeout),
            Field(L("Интервал, мс", "Interval, ms"), interval), Field(L("Параллельно", "Workers"), parallel), echo));
        var adapterButton = AsyncButton(L("Адаптеры", "Adapters"), async () => output.Text = await Task.Run(WindowsNetwork.DescribeNetwork));
        var routeButton = AsyncButton(L("Таблица маршрутов", "Route table"), () =>
            RunJobAsync(async stop => output.Text = await WindowsNetwork.RoutesAsync(stop)));
        page.Children.Add(RowOf(AsyncButton(L("Проверить адрес", "Test endpoint"), async () =>
        {
            var method = (Method)methods.SelectedItem;
            if (method == Method.UdpEcho && echo.IsChecked != true)
                throw new ArgumentException(L("Подтвердите доступ к UDP echo.", "Confirm authorization for the UDP echo endpoint."));
            var target = new Target("custom:" + Guid.NewGuid().ToString("N"), method == Method.UdpEcho ? "approved-echo" : "custom",
                destination.Text.Trim(), destination.Text.Trim(), method, int.Parse(port.Text));
            var options = ReadOptions(count, timeout, interval, parallel, family);
            if (target.Endpoint.Length == 0 || target.Port is < 1 or > 65535 || connectionName.Text.Trim().Length == 0)
                throw new ArgumentException(L("Укажите хост, порт 1–65535 и название подключения.", "Enter a host, port 1–65535, and connection label."));
            output.Clear();
            await RunJobAsync(async stop =>
            {
                var result = await new Runner(probes).RunAsync([target], options, connectionName.Text,
                    (_, sample) => Dispatcher.BeginInvoke(() =>
                    {
                        output.AppendText($"{sample.Time.ToLocalTime():T}   {Number(sample.Ms)} ms   {sample.Detail}\n");
                        output.ScrollToEnd();
                    }), stop);
                if (result.Series.FirstOrDefault() is { } series)
                {
                    var metrics = Metrics.From(series);
                    output.AppendText($"Min / P50 / P95 / P99 / Max: {Number(metrics.Min)} / {Number(metrics.Median)} / " +
                        $"{Number(metrics.P95)} / {Number(metrics.P99)} / {Number(metrics.Max)} ms\n" +
                        $"Jitter: {Number(metrics.Jitter)} ms · Failures: {Number(metrics.FailurePercent)}% · Echo misses: {Number(metrics.EchoMissPercent)}%\n");
                }
                SaveRun(result);
            });
        }, true), AsyncButton(L("Маршрут ICMP (IPv4)", "ICMP traceroute (IPv4)"), () =>
            RunJobAsync(async stop =>
            {
                output.Clear();
                await probes.TraceAsync(destination.Text.Trim(), AddressMode.IPv4, 24, 1250,
                    hop => output.AppendText($"{hop.Ttl,2}  {hop.Address ?? "*",-36}   {hop.Status}  {hop.DestinationRttMs}\n"), stop);
            })), adapterButton, routeButton, AsyncButton(L("Проверить шлюзы", "Test gateways"), () =>
            RunJobAsync(async stop =>
            {
                var gateways = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
                    .SelectMany(n => n.GetIPProperties().GatewayAddresses).Select(a => a.Address.ToString()).Distinct().ToArray();
                output.Clear();
                foreach (string address in gateways)
                {
                    var reply = await probes.MeasureAsync(new("gateway", "local", address, address, Method.Icmp),
                        new ProbeOptions(1, 1500), stop);
                    output.AppendText($"{address}   {Number(reply.Ms)} ms   {reply.Detail}\n");
                    await Task.Delay(250, stop);
                }
                if (gateways.Length == 0) output.Text = L("Windows не сообщает активный шлюз.", "Windows reports no active gateway.");
            })), Button(L("Остановить", "Stop"), () => active?.Cancel())));
        page.Children.Add(output);
        Subheading(L("Скорость и Bufferbloat", "Throughput and bufferbloat"));
        Paragraph(L("Два параллельных потока по 12 МиБ на каждое направление. Bufferbloat показывает изменение HTTP-задержки под нагрузкой при наличии не менее трёх отсчётов. Используйте сервер с явно разрешёнными тестами.",
            "Two parallel 12 MiB streams per direction. Bufferbloat reports the change in HTTP latency under load when at least three samples are available. Choose a server that permits these transfers."));
        const string speedOrigin = "https://dee47.ru/windows-benchmark/speed/";
        var down = Entry(speedOrigin + "download.bin", 270);
        var up = Entry(speedOrigin + "upload", 270);
        var latency = Entry(speedOrigin + "ping", 270);
        page.Children.Add(RowOf(Field("Download GET", down), Field("Upload POST", up), Field("Latency GET", latency)));
        async Task Transfer(bool loaded) => await RunJobAsync(async stop =>
        {
            output.Clear();
            var progress = new Progress<string>(phase => output.AppendText(phase + "\n"));
            TransferResult result = await Throughput.RunAsync(new(down.Text, up.Text, latency.Text), loaded,
                phase => ((IProgress<string>)progress).Report(phase), stop);
            output.AppendText($"↓ {Number(result.DownloadMbps)} Mbps   ↑ {Number(result.UploadMbps)} Mbps\n");
            if (loaded) output.AppendText($"Idle: {Number(result.IdleMs)} ms (n={result.IdleSamples})\n" +
                $"↓ Δ {Number(result.DownloadLoadedMs - result.IdleMs)} ms (n={result.DownSamples})\n" +
                $"↑ Δ {Number(result.UploadLoadedMs - result.IdleMs)} ms (n={result.UpSamples})\n");
        });
        page.Children.Add(RowOf(AsyncButton("Speedtest", () => Transfer(false)), AsyncButton("Bufferbloat", () => Transfer(true))));
        Subheading(L("Диагностика Proxmox", "Proxmox diagnostics"));
        Paragraph(L("Проверка DNS, ICMP, доступности порта управления и TLS. Для TLS требуется действующая цепочка сертификатов. Запросы к административным API не выполняются.",
            "Check DNS, ICMP, management port reachability and TLS. TLS requires a trusted certificate chain. No requests are sent to administrative APIs."));
        var proxmox = Entry("", 255);
        var proxmoxPort = Entry("8006", 70, 5);
        var proxmoxReport = Output("", 132);
        page.Children.Add(RowOf(Field(L("Имя или IP сервера", "Server name or IP"), proxmox),
            Field(L("Порт", "Port"), proxmoxPort), AsyncButton(L("Проверить Proxmox", "Test Proxmox"), () =>
                RunJobAsync(async stop =>
                {
                    if (proxmox.Text.Trim().Length == 0 || !int.TryParse(proxmoxPort.Text, out int number) || number is < 1 or > 65535)
                        throw new ArgumentException(L("Укажите имя сервера и порт 1–65535.", "Enter a server name and port 1–65535."));
                    var target = new Target("proxmox", "local", "Proxmox", proxmox.Text.Trim(), Method.Dns, number);
                    proxmoxReport.Clear();
                    foreach (var method in new[] { Method.Dns, Method.Icmp, Method.Tcp, Method.Tls })
                    {
                        stop.ThrowIfCancellationRequested();
                        var sample = await probes.MeasureAsync(target with { Method = method }, new(1, 2000), stop);
                        proxmoxReport.AppendText($"{method}: {Number(sample.Ms)} ms · {sample.Detail}\n");
                        await Task.Delay(250, stop);
                    }
                }))));
        page.Children.Add(proxmoxReport);
    }
}
