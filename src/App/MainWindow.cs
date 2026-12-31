using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Dee47.Benchmark.Desktop;

internal sealed partial class MainWindow : Window
{
    private readonly StackPanel menu = new() { Margin = new(12, 4, 12, 10) };
    private readonly StackPanel page = new() { Margin = new(26, 16, 26, 24) };
    private readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock footer = new() { TextWrapping = TextWrapping.Wrap, Margin = new(18, 8, 18, 8) };
    private readonly Forms.NotifyIcon tray = new() { Icon = System.Drawing.SystemIcons.Application, Text = "dee47 Network Benchmark" };
    private readonly DispatcherTimer monitorTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(4) };
    private readonly Probes probes = new();
    private readonly string settingsPath = Path.Combine(Data.Folder, "settings.json");
    private readonly string gamesPath = Path.Combine(Data.Folder, "games.json");
    private readonly List<Run> runs = [];
    private readonly List<GameRun> gameRuns = [];
    private Settings settings;
    private CancellationTokenSource? active;
    private UpdateService? updater;
    private Window? overlay;
    private bool exiting;
    private int currentPage;
    private string? storageProblem;

    private string L(string ru, string en) => (settings.Language.Length == 0
        ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : settings.Language) == "ru" ? ru : en;
    private static string Number(double? value) => value?.ToString("0.##", CultureInfo.CurrentCulture) ?? "—";

    public MainWindow(bool telemetry, bool smoke = false)
    {
        settings = new();
        try { settings = Data.Read<Settings>(settingsPath) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException) { storageProblem = e.Message; }
        if (settings.Language is not ("" or "ru" or "en") || settings.Theme is not ("system" or "light" or "dark") ||
            settings.Channel is not ("stable" or "beta")) settings = new();
        try { runs.AddRange(Data.LoadRuns()); gameRuns.AddRange(Data.Read<GameRun[]>(gamesPath) ?? []); }
        catch (Exception e) when (e is IOException or JsonException) { storageProblem = e.Message; }

        Title = "dee47 Network Benchmark";
        Width = 1200;
        Height = 820;
        MinWidth = 850;
        MinHeight = 570;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new("Segoe UI");
        FontSize = 14;
        ApplyTheme();
        SetResourceReference(BackgroundProperty, "Base");
        SetResourceReference(ForegroundProperty, "Ink");

        var root = new Grid();
        root.ColumnDefinitions.Add(new() { Width = new(235) });
        root.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var nav = new DockPanel();
        nav.SetResourceReference(Panel.BackgroundProperty, "Panel");
        var brand = Text("dee47.", 26, "Accent");
        brand.FontWeight = FontWeights.Black;
        brand.Margin = new(17, 15, 10, 12);
        DockPanel.SetDock(brand, Dock.Top);
        nav.Children.Add(brand);
        nav.Children.Add(new ScrollViewer { Content = menu, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        root.Children.Add(nav);
        scroll.Content = page;
        Grid.SetColumn(scroll, 1);
        root.Children.Add(scroll);
        Grid.SetRow(footer, 1);
        Grid.SetColumnSpan(footer, 2);
        footer.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        root.Children.Add(footer);
        Content = root;

        tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowWindow);
        SetupTray();
        monitorTimer.Tick += async (_, _) => await TickMonitorAsync();
        updateTimer.Tick += async (_, _) => { if (settings.Updates) await CheckUpdatesAsync(false); };
        SystemEvents.UserPreferenceChanged += OnSystemPreference;
        Loaded += async (_, _) =>
        {
            if (!smoke)
            {
                if (settings.Updates) await CheckUpdatesAsync(false);
                updateTimer.Start();
            }
        };
        Closing += (_, args) =>
        {
            if (!exiting && settings.Tray)
            {
                args.Cancel = true;
                tray.Visible = true;
                Hide();
                return;
            }
            StopMonitor();
            active?.Cancel();
            updateTimer.Stop();
            tray.Dispose();
            overlay?.Close();
            SystemEvents.UserPreferenceChanged -= OnSystemPreference;
        };
        Closed += (_, _) => { updater?.Dispose(); probes.Dispose(); };
        ShowPage(telemetry ? 3 : 0);
        SetStatus(storageProblem is null ? L("Готово", "Ready") : L("Ошибка чтения данных: ", "Could not read local data: ") + storageProblem);
    }

    private string[] PageNames() =>
    [
        L("Главная", "Home"), L("Тестирование сервисов", "Service tests"), L("Географические тесты", "Geographic tests"),
        L("Игровой мониторинг", "Game monitoring"), "R.E.P.O. / Photon", L("Диагностика сети", "Network diagnostics"),
        L("История", "History"), L("Сравнение VPN", "Compare VPNs"), L("Обратная связь", "Feedback"),
        L("Настройки", "Settings"), L("Обновления", "Updates"), L("Справка и методология", "Help and methodology"),
        L("О программе", "About")
    ];

    private void ShowPage(int index)
    {
        currentPage = index;
        menu.Children.Clear();
        page.Children.Clear();
        var titles = PageNames();
        for (int i = 0; i < titles.Length; i++)
        {
            int destination = i;
            var button = Button(titles[i], () => ShowPage(destination), i == index);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Margin = new(0, 0, 0, 4);
            menu.Children.Add(button);
        }
        var heading = Text(index == 0 ? "Network Benchmark" : titles[index], 32);
        heading.FontWeight = FontWeights.Bold;
        heading.Margin = new(0, 0, 0, 11);
        page.Children.Add(heading);
        scroll.ScrollToTop();
        switch (index)
        {
            case 0: Home(); break;
            case 1: ServiceTests(false); break;
            case 2: ServiceTests(true); break;
            case 3: MonitorPage(false); break;
            case 4: MonitorPage(true); break;
            case 5: Diagnostics(); break;
            case 6: History(); break;
            case 7: ComparisonPage(); break;
            case 8: Feedback(); break;
            case 9: Preferences(); break;
            case 10: UpdatePage(); break;
            case 11: Methodology(); break;
            case 12: About(); break;
        }
    }

    private void Home()
    {
        Paragraph(L("Проверяйте доступ к сервисам, находите проблемы маршрута и сравнивайте подключения VPN по воспроизводимым измерениям.",
            "Measure access to services, diagnose routes, and compare VPN connections with repeatable local tests."));
        var cards = Row();
        cards.Children.Add(Button(L("Тестировать сервисы", "Test services"), () => ShowPage(1), true));
        cards.Children.Add(Button(L("Мониторинг игр", "Monitor games"), () => ShowPage(3)));
        cards.Children.Add(Button(L("Проверить сеть", "Diagnose network"), () => ShowPage(5)));
        page.Children.Add(cards);
        Subheading(L("Локальная история", "Local history"));
        Paragraph(L($"Сохранённые тесты: {runs.Count}. Игровые сессии: {gameRuns.Count}.",
            $"Saved tests: {runs.Count}. Game sessions: {gameRuns.Count}."));
        if (runs.FirstOrDefault() is { } recent)
        {
            var series = recent.Series.FirstOrDefault();
            Paragraph(L($"Последний тест: {recent.Connection}, {recent.Time.ToLocalTime():g}.",
                $"Last test: {recent.Connection}, {recent.Time.ToLocalTime():g}."));
            if (series is not null)
            {
                var chart = NewChart("ms");
                chart.Labels = [DisplayName(series.Target)];
                chart.Set(series.Samples.Select(s => s.Ms).ToArray());
                page.Children.Add(chart);
            }
        }
    }

    private void Preferences()
    {
        var language = Choice(new[] { L("Системный", "System"), "Русский", "English" },
            settings.Language == "ru" ? 1 : settings.Language == "en" ? 2 : 0);
        var theme = Choice(new[] { L("Системная", "System"), L("Светлая", "Light"), L("Тёмная", "Dark") },
            Array.IndexOf(new[] { "system", "light", "dark" }, settings.Theme));
        var hide = Check(L("Сворачивать в область уведомлений при закрытии", "Keep running in the system tray"), settings.Tray);
        var updates = Check(L("Автоматически проверять обновления", "Check for updates automatically"), settings.Updates);
        page.Children.Add(RowOf(Field(L("Язык", "Language"), language), Field(L("Тема", "Theme"), theme)));
        page.Children.Add(hide);
        page.Children.Add(updates);
        page.Children.Add(RowOf(Button(L("Сохранить", "Save"), () =>
        {
            settings = settings with { Language = new[] { "", "ru", "en" }[language.SelectedIndex],
                Theme = new[] { "system", "light", "dark" }[theme.SelectedIndex], Tray = hide.IsChecked == true,
                Updates = updates.IsChecked == true };
            SaveSettings();
            SetupTray();
            ApplyTheme();
            ShowPage(9);
        }, true), Button(L("Открыть папку данных", "Open data folder"), () =>
        {
            Directory.CreateDirectory(Data.Folder);
            Program.Open(Data.Folder);
        })));
    }

    private void About()
    {
        Paragraph($"dee47 Network Benchmark · {Program.Version} · Windows x64");
        Paragraph(L("Тесты выполняются с этого устройства, история и настройки сохраняются локально. Лицензия MIT.",
            "Measurements run on this device. History and settings stay local. MIT license."));
        page.Children.Add(RowOf(Link("dee47.ru", "https://dee47.ru/vpn-benchmark/"),
            Link(L("Исходный код", "Source code"), Program.Repository),
            Link("MIT", Program.Repository + "/blob/main/LICENSE")));
    }

    private void Methodology()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "docs", L("methodology.ru.md", "methodology.md"));
        if (File.Exists(path)) page.Children.Add(Output(File.ReadAllText(path), 490));
        page.Children.Add(RowOf(Link(L("Документация с источниками", "Documentation and sources"),
            Program.Repository + "/blob/main/docs/" + L("methodology.ru.md", "methodology.md"))));
    }

    private void ApplyTheme()
    {
        bool dark = settings.Theme == "dark" || settings.Theme == "system" &&
            Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        string[] colors = dark
            ? ["#06120e", "#0d211a", "#e6fff5", "#9acdb8", "#3ef0b4", "#ffd166", "#2c6b56", "#03150e", "#173528"]
            : ["#ffe9f3", "#fff8fb", "#2a0f2e", "#7a4f78", "#b5136a", "#7c3aed", "#d9a5c4", "#ffffff", "#ffd1e6"];
        string[] keys = ["Base", "Panel", "Ink", "Muted", "Accent", "Accent2", "Line", "OnAccent", "Hover"];
        for (int i = 0; i < keys.Length; i++)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
            brush.Freeze();
            Resources[keys[i]] = brush;
        }
        foreach (Chart chart in page.Children.OfType<Chart>()) chart.InvalidateVisual();
        if (overlay is not null) overlay.Background = (Brush)Resources["Panel"];
        if (overlayText is not null) overlayText.Foreground = (Brush)Resources["Ink"];
    }

    private void OnSystemPreference(object sender, UserPreferenceChangedEventArgs e)
    {
        if (settings.Theme == "system") Dispatcher.BeginInvoke(() => { ApplyTheme(); InvalidateVisual(); });
    }

    private void SetupTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(L("Открыть", "Open"), null, (_, _) => Dispatcher.Invoke(ShowWindow));
        menu.Items.Add(L("Компактное окно", "Compact overlay"), null, (_, _) => Dispatcher.Invoke(ShowOverlay));
        menu.Items.Add(L("Выход", "Exit"), null, (_, _) => Dispatcher.Invoke(Exit));
        tray.ContextMenuStrip?.Dispose();
        tray.ContextMenuStrip = menu;
        tray.Visible = settings.Tray;
    }

    private void ShowWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }
    private void Exit() { exiting = true; Close(); }
    private void SaveSettings() => Data.Write(settingsPath, settings);
    private void SetStatus(string value) => footer.Text = value;

    private static TextBlock Text(string text, double size = 14, string color = "Ink")
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, color);
        return block;
    }
    private void Paragraph(string text)
    {
        var block = Text(text, 14, "Muted");
        block.Margin = new(0, 0, 0, 12);
        page.Children.Add(block);
    }
    private void Subheading(string text)
    {
        var block = Text(text, 19);
        block.FontWeight = FontWeights.SemiBold;
        block.Margin = new(0, 13, 0, 8);
        page.Children.Add(block);
    }
    private Button Button(string label, Action click, bool accent = false)
    {
        var button = new Button { Content = label, Padding = new(11, 6, 11, 6), Margin = new(0, 0, 7, 7),
            MinHeight = 32, Cursor = System.Windows.Input.Cursors.Hand };
        button.SetResourceReference(BackgroundProperty, accent ? "Accent" : "Panel");
        button.SetResourceReference(ForegroundProperty, accent ? "OnAccent" : "Ink");
        button.SetResourceReference(BorderBrushProperty, accent ? "Accent" : "Line");
        button.Click += (_, _) =>
        {
            try { click(); }
            catch (Exception e) { SetStatus(e.Message); }
        };
        return button;
    }
    private Button AsyncButton(string title, Func<Task> click, bool accent = false)
    {
        var button = Button(title, () => { }, accent);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await click(); }
            catch (OperationCanceledException) { SetStatus(L("Остановлено или истекло время ожидания.", "Cancelled or timed out.")); }
            catch (Exception e) { SetStatus(e.Message); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }
    private Button Link(string label, string url) => Button(label, () => Program.Open(url));
    private static WrapPanel Row() => new() { Margin = new(0, 3, 0, 5) };
    private static WrapPanel RowOf(params UIElement[] elements)
    {
        var panel = Row();
        foreach (var e in elements) panel.Children.Add(e);
        return panel;
    }
    private static StackPanel Field(string label, Control control)
    {
        AutomationProperties.SetName(control, label);
        var panel = new StackPanel { Margin = new(0, 0, 12, 8) };
        var caption = Text(label, 12, "Muted");
        caption.Margin = new(0, 0, 0, 3);
        panel.Children.Add(caption);
        panel.Children.Add(control);
        return panel;
    }
    private static TextBox Entry(string text = "", double width = 126, int maximum = 2048)
    {
        var box = new TextBox { Text = text, Width = width, MinHeight = 30, MaxLength = maximum, Padding = new(6, 4, 6, 4) };
        box.SetResourceReference(BackgroundProperty, "Panel");
        box.SetResourceReference(ForegroundProperty, "Ink");
        box.SetResourceReference(BorderBrushProperty, "Line");
        box.SetResourceReference(TextBox.CaretBrushProperty, "Ink");
        return box;
    }
    private static TextBox Output(string text, double height)
    {
        var box = Entry(text, double.NaN, 0);
        box.Height = height;
        box.IsReadOnly = true;
        box.AcceptsReturn = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        box.Margin = new(0, 5, 0, 10);
        return box;
    }
    private static ComboBox Choice(System.Collections.IEnumerable values, int index = 0, double width = 135)
    {
        var combo = new ComboBox { ItemsSource = values, SelectedIndex = index, Width = width, MinHeight = 30,
            Padding = new(5, 3, 5, 3) };
        combo.SetResourceReference(BorderBrushProperty, "Line");
        return combo;
    }
    private static CheckBox Check(string label, bool value = false)
    {
        var box = new CheckBox { Content = label, IsChecked = value, Margin = new(0, 4, 12, 9) };
        box.SetResourceReference(ForegroundProperty, "Ink");
        return box;
    }

    private static DataGrid Table(double height, params (string Title, string Property)[] columns)
    {
        var grid = new DataGrid { Height = height, AutoGenerateColumns = false, IsReadOnly = true,
            CanUserAddRows = false, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            HeadersVisibility = DataGridHeadersVisibility.Column, SelectionMode = DataGridSelectionMode.Single,
            Margin = new(0, 4, 0, 10), ColumnWidth = DataGridLength.SizeToHeader };
        grid.SetResourceReference(DataGrid.BackgroundProperty, "Panel");
        grid.SetResourceReference(DataGrid.RowBackgroundProperty, "Panel");
        grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "Base");
        grid.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "Line");
        grid.SetResourceReference(ForegroundProperty, "Ink");
        var headers = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        headers.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("Base")));
        headers.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension("Ink")));
        headers.Setters.Add(new Setter(PaddingProperty, new Thickness(7)));
        grid.ColumnHeaderStyle = headers;
        foreach (var (title, property) in columns) grid.Columns.Add(new DataGridTextColumn
        {
            Header = title, Binding = new Binding(property) { TargetNullValue = "—", StringFormat = "{0:0.##}" },
            SortMemberPath = property, MinWidth = 72
        });
        return grid;
    }

    private Chart NewChart(string unit) => new() { Unit = unit, Empty = L("Нет измерений", "No measurements"),
        Height = 156, Margin = new(0, 3, 0, 10) };

    private string DisplayName(Target target) => string.IsNullOrWhiteSpace(target.NameRu)
        ? target.Name : L(target.NameRu, target.Name);
}
