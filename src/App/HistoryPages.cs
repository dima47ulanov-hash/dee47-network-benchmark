using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Dee47.Benchmark.Desktop;

internal sealed partial class MainWindow
{
    private sealed record HistoryItem(Run Run)
    {
        public string Caption => $"{Run.Time.ToLocalTime():g} · {Run.Connection} · {Run.Series.Length}" +
            (Run.Origin == "web-v2" ? " · Web" : "");
    }
    private sealed record GameItem(GameRun Run)
    {
        public string Caption => $"{Run.Start.ToLocalTime():g} · {Run.Game} · {Run.Vpn} · {Run.Role}";
    }
    private static ListBox Picker(double height, bool multi = false)
    {
        var list = new ListBox { Height = height, DisplayMemberPath = "Caption",
            SelectionMode = multi ? SelectionMode.Extended : SelectionMode.Single, Margin = new(0, 3, 0, 8) };
        list.SetResourceReference(BackgroundProperty, "Panel");
        list.SetResourceReference(ForegroundProperty, "Ink");
        list.SetResourceReference(BorderBrushProperty, "Line");
        return list;
    }

    private void History()
    {
        var filter = Entry("", 210, 100);
        var list = Picker(126);
        var results = ResultsTable();
        var chart = NewChart("ms");
        void Refresh() => list.ItemsSource = runs.Where(r => r.Connection.Contains(filter.Text.Trim(),
                StringComparison.OrdinalIgnoreCase) || r.Series.Any(s => DisplayName(s.Target).Contains(filter.Text.Trim(),
                StringComparison.OrdinalIgnoreCase))).Select(r => new HistoryItem(r)).ToArray();
        Refresh();
        filter.TextChanged += (_, _) => Refresh();
        list.SelectionChanged += (_, _) =>
        {
            results.ItemsSource = (list.SelectedItem as HistoryItem)?.Run.Series.Select(Result).ToArray();
            results.SelectedIndex = 0;
        };
        results.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is HistoryItem item && results.SelectedItem is ResultRow row &&
                item.Run.Series.FirstOrDefault(x => x.Target == row.Target) is { } series)
            {
                chart.Labels = [row.Name];
                chart.Set(series.Samples.Select(s => s.Ms).ToArray());
            }
            else chart.Set([]);
        };
        page.Children.Add(RowOf(Field(L("Поиск по истории", "Filter history"), filter),
            Button(L("Экспорт JSON", "Export JSON"), () => Export(false)),
            Button(L("Экспорт CSV", "Export CSV"), () => Export(true)),
            Button(L("Импорт JSON / CSV", "Import JSON / CSV"), Import)));
        page.Children.Add(list);
        page.Children.Add(results);
        page.Children.Add(chart);

        void Export(bool csv)
        {
            var dialog = new SaveFileDialog { Filter = csv ? "CSV (*.csv)|*.csv" : "JSON (*.json)|*.json",
                FileName = csv ? "dee47-benchmarks.csv" : "dee47-benchmarks.json", AddExtension = true };
            if (dialog.ShowDialog(this) != true) return;
            var selected = list.SelectedItem is HistoryItem item ? [item.Run] : runs.ToArray();
            if (csv) Data.WriteBytes(dialog.FileName, Encoding.UTF8.GetPreamble().Concat(
                Encoding.UTF8.GetBytes(Data.ExportCsv(selected))).ToArray());
            else Data.Write(dialog.FileName, selected);
            SetStatus(L("Файл экспортирован.", "Export saved."));
        }

        void Import()
        {
            var dialog = new OpenFileDialog { Filter = "JSON / CSV (*.json;*.csv)|*.json;*.csv|JSON (*.json)|*.json|CSV (*.csv)|*.csv" };
            if (dialog.ShowDialog(this) != true) return;
            if (new FileInfo(dialog.FileName).Length > 16 * 1024 * 1024)
                throw new InvalidDataException(L("Размер файла превышает 16 МиБ.", "Import exceeds 16 MiB."));
            var incoming = Path.GetExtension(dialog.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase)
                ? Data.ImportCsv(dialog.FileName) : WebImport.ReadJson(dialog.FileName);
            var merged = Data.MergeRuns(runs, incoming);
            Data.Write(Path.Combine(Data.Folder, "history.json"), merged);
            runs.Clear();
            runs.AddRange(merged);
            Refresh();
            SetStatus(L("Импорт завершён.", "Import complete."));
        }

        Subheading(L("Игровые сессии", "Game sessions"));
        var games = Picker(120);
        var gameDetails = Output("", 125);
        var gameTraffic = NewChart("KiB/s");
        gameTraffic.Labels = [L("Входящий", "Incoming"), L("Исходящий", "Outgoing")];
        games.ItemsSource = gameRuns.Select(x => new GameItem(x)).ToArray();
        games.SelectionChanged += (_, _) =>
        {
            if (games.SelectedItem is not GameItem item) return;
            GameRun game = item.Run;
            gameDetails.Text = $"{game.Game} · {game.Vpn} · {game.Role}\n" +
                $"{game.End - game.Start:hh\\:mm\\:ss} · {TrafficTotal(game)}\n" +
                string.Join("\n", game.Remote.Where(r => r.Remote != "—").Select(r =>
                    $"{r.Protocol}   {r.Remote}   TCP RTT: {Number(r.TcpRttMs)}"));
            gameTraffic.Set(game.Traffic.Select(x => (double?)x.Incoming).ToArray(),
                game.Traffic.Select(x => (double?)x.Outgoing).ToArray());
        };
        page.Children.Add(games);
        page.Children.Add(gameDetails);
        page.Children.Add(gameTraffic);
    }

    private string TrafficTotal(GameRun game) => game.Captured
        ? $"↓ {game.BytesIn:N0} B · ↑ {game.BytesOut:N0} B · " + L($"пропущено ETW: {game.LostEtwEvents}", $"ETW lost: {game.LostEtwEvents}")
        : L("Нет данных ETW", "No ETW data");

    private void ComparisonPage()
    {
        Paragraph(L("Выберите несколько тестов Ctrl+щелчком. Сравнение использует одинаковый адрес, метод и параметры. Вес ресурса от 0 до 100, ноль исключает его из расчёта.",
            "Ctrl-click several tests. Comparisons use matching endpoints, methods and test settings. Endpoint weights range from 0 to 100. Zero excludes an endpoint."));
        var order = runs.Select(run => new HistoryItem(run)).ToArray();
        var choose = Picker(140, true);
        choose.ItemsSource = order;
        var baseline = Choice(order, order.Length == 0 ? -1 : 0, 262);
        baseline.DisplayMemberPath = "Caption";
        var endpoints = Choice(Array.Empty<Target>(), -1, 200);
        endpoints.DisplayMemberPath = "Name";
        var weights = new Dictionary<string, double>();
        var weight = Entry("1", 64, 6);
        endpoints.SelectionChanged += (_, _) => weight.Text = endpoints.SelectedItem is Target target ?
            weights.GetValueOrDefault(target.Id, 1).ToString(CultureInfo.CurrentCulture) : "1";
        void IncludeBaseline()
        {
            if (baseline.SelectedItem is HistoryItem item)
            {
                endpoints.ItemsSource = item.Run.Series.Select(s => s.Target).ToArray();
                endpoints.SelectedIndex = 0;
            }
        }
        baseline.SelectionChanged += (_, _) => IncludeBaseline();
        IncludeBaseline();
        page.Children.Add(choose);
        page.Children.Add(RowOf(Field(L("Базовый тест", "Baseline"), baseline), Field(L("Ресурс", "Endpoint"), endpoints),
            Field(L("Вес", "Weight"), weight), Button(L("Применить вес", "Apply weight"), () =>
            {
                if (endpoints.SelectedItem is not Target target) return;
                double value = double.Parse(weight.Text, CultureInfo.CurrentCulture);
                if (!double.IsFinite(value) || value is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(value));
                weights[target.Id] = value;
                SetStatus($"{DisplayName(target)} · {value}");
            })));
        var score = Output("", 96);
        var grid = Table(204, (L("Ресурс", "Endpoint"), "Target"), (L("Метод", "Method"), "Method"),
            (L("Подключение", "Connection"), "Connection"), ("P50 ms", "Median"),
            ("Δ ms", "DeltaMs"), ("Δ %", "DeltaPercent"), (L("Джиттер", "Jitter"), "Jitter"),
            (L("Ошибки %", "Failures %"), "FailurePercent"), (L("Баллы", "Points"), "Score"));
        var chart = NewChart("ms");
        chart.Labels = [L("P50 по строкам", "P50 by table row")];
        page.Children.Add(RowOf(Button(L("Сравнить тесты", "Compare tests"), () =>
        {
            if (baseline.SelectedItem is not HistoryItem reference) return;
            var selected = choose.SelectedItems.Cast<HistoryItem>().Where(i => i.Run.Id != reference.Run.Id).ToArray();
            var group = selected.Prepend(reference).Select(i => i.Run with { Connection = i.Caption }).ToArray();
            var comparison = Compare.Runs(group, weights);
            grid.ItemsSource = comparison;
            chart.Set(comparison.Select(x => x.Median).ToArray());
            score.Text = comparison.Length == 0 ? L("Нет сопоставимых серий.", "No comparable series.") :
                string.Join("\n", comparison.GroupBy(c => c.Connection)
                    .Select(g => (Connection: g.Key, Points: g.Sum(x => x.Score) / g.Sum(x => x.Weight)))
                    .OrderByDescending(x => x.Points).Select(x => $"{Number(x.Points)}/100 · {x.Connection}"));
        }, true)));
        page.Children.Add(score);
        page.Children.Add(grid);
        page.Children.Add(chart);

        Subheading(L("Игровые сессии одной игры и роли", "Game sessions with the same game and role"));
        Paragraph(L("Трафик показывает нагрузку сессии, а не качество VPN. Сравнение не оценивает игровой RTT или потери, если их не сообщила игра.",
            "Traffic describes session load. The comparison cannot rate game RTT or packet loss without game-provided metrics."));
        var games = Picker(116, true);
        games.ItemsSource = gameRuns.Select(x => new GameItem(x)).ToArray();
        var report = Output("", 118);
        page.Children.Add(games);
        page.Children.Add(RowOf(Button(L("Сравнить игровые сессии", "Compare game sessions"), () =>
        {
            var selected = games.SelectedItems.Cast<GameItem>().Select(x => x.Run).ToArray();
            if (selected.Length < 2 || selected.Select(r => (r.Game, r.Role)).Distinct().Count() != 1)
                throw new ArgumentException(L("Выберите две или более сессии одной игры и роли.",
                    "Select two or more sessions with the same game and role."));
            report.Text = string.Join("\n", selected.Select(x =>
                $"{x.Vpn} · {x.Start.ToLocalTime():g} · {x.End - x.Start:hh\\:mm\\:ss} · {TrafficTotal(x)}"));
        })));
        page.Children.Add(report);
    }
}
