using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Dee47.Benchmark.Desktop;

internal sealed partial class MainWindow
{
    private bool checkingUpdates;
    private string? downloadedName;
    private string updateMessage = "";
    private int updateProgress;

    private void Feedback()
    {
        Paragraph(L("Сообщения через dee47.ru попадают в закрытую очередь модерации. Диагностический отчёт можно просмотреть перед отправкой.",
            "Messages submitted through dee47.ru go to a private moderation queue. You can preview the diagnostic report before sending."));
        page.Children.Add(RowOf(Link(L("Сообщить об ошибке", "Report a bug"), Program.Repository + "/issues/new?template=bug.yml"),
            Link(L("Предложить функцию", "Suggest a feature"), Program.Repository + "/issues/new?template=feature.yml"),
            Link("Discussions", Program.Repository + "/discussions"),
            Link(L("Дорожная карта", "Roadmap"), Program.Repository + "/blob/main/docs/roadmap.md"),
            Link(L("Исходный код", "Source"), Program.Repository)));
        var kind = Choice(new[] { L("Ошибка", "Bug"), L("Предложение", "Suggestion") }, 0, 168);
        var title = Entry("", 280, 100);
        var message = Entry("", double.NaN, 4000);
        message.AcceptsReturn = true;
        message.TextWrapping = TextWrapping.Wrap;
        message.Height = 125;
        message.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var include = Check(L("Приложить показанный диагностический отчёт", "Attach the diagnostic report shown below"));
        var preview = Output("", 120);
        var report = new { version = Program.Version, windowsBuild = Environment.OSVersion.Version.Build,
            arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            savedBenchmarks = runs.Count, savedGameSessions = gameRuns.Count };
        include.Checked += (_, _) => preview.Text = JsonSerializer.Serialize(report, Data.Json);
        include.Unchecked += (_, _) => preview.Clear();
        page.Children.Add(RowOf(Field(L("Тип", "Type"), kind), Field(L("Тема", "Title"), title)));
        page.Children.Add(Field(L("Сообщение", "Message"), message));
        page.Children.Add(include);
        page.Children.Add(preview);
        page.Children.Add(RowOf(AsyncButton(L("Отправить на dee47.ru", "Send to dee47.ru"), async () =>
        {
            if (title.Text.Trim().Length < 3 || message.Text.Trim().Length < 10)
                throw new ArgumentException(L("Заполните тему и сообщение.", "Enter a title and message."));
            if (MessageBox.Show(L("Отправить этот текст и выбранное вложение на dee47.ru?",
                "Send this text and the selected attachment to dee47.ru?"), Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
                { Timeout = TimeSpan.FromSeconds(15) };
            using var response = await client.PostAsJsonAsync("https://dee47.ru/api/windows-benchmark/feedback", new
            {
                kind = kind.SelectedIndex == 0 ? "bug" : "feature", title = title.Text.Trim(),
                message = message.Text.Trim(), diagnostics = include.IsChecked == true ? report : null
            }, Data.Json);
            if ((int)response.StatusCode == 429)
                throw new InvalidOperationException(L("Превышен лимит обращений. Повторите позже.", "Feedback rate limit reached. Retry later."));
            response.EnsureSuccessStatusCode();
            var reply = await response.Content.ReadFromJsonAsync<FeedbackReceipt>(Data.Json);
            SetStatus(L("Обращение принято: ", "Feedback received: ") + reply?.Id);
            title.Clear();
            message.Clear();
            include.IsChecked = false;
        }, true)));
    }

    private sealed record FeedbackReceipt(string Id);

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (checkingUpdates || (!manual && settings.DeferUntil > DateTimeOffset.UtcNow)) return;
        checkingUpdates = true;
        try
        {
            updater ??= new UpdateService(settings.Channel);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await updater.CheckAsync(timeout.Token);
            downloadedName = await updater.ReadyPackageAsync(timeout.Token);
            updateProgress = downloadedName is null ? 0 : 100;
            if (updater.Available is { } available)
            {
                updateMessage = L($"Доступна версия {available.TargetFullRelease.Version}.",
                    $"Version {available.TargetFullRelease.Version} is available.");
                if (!manual && !IsVisible && tray.Visible)
                {
                    tray.BalloonTipTitle = "dee47 Network Benchmark";
                    tray.BalloonTipText = updateMessage;
                    tray.ShowBalloonTip(4500);
                }
                SetStatus(updateMessage);
            }
            else if (updater.Policy?.Withdrawn == true) updateMessage = L("Релиз отозван.", "The release was withdrawn.");
            else if (updater.Manager?.IsInstalled != true) updateMessage =
                L("Для этой сборки доступны ручные загрузки.", "Manual downloads are available for this build.");
            else updateMessage = L("Подтверждённых обновлений нет.", "No verified update available.");
        }
        catch (Exception e)
        {
            updateMessage = L("Проверка обновлений: ", "Update check: ") + e.Message;
            if (manual) SetStatus(updateMessage);
        }
        finally
        {
            checkingUpdates = false;
            if (currentPage == 10) ShowPage(10);
        }
    }

    private void UpdatePage()
    {
        Paragraph($"{L("Текущая версия", "Installed version")} · {Program.Version}");
        if (updateMessage.Length != 0) Paragraph(updateMessage);
        var channel = Choice(new[] { "Stable", "Beta" }, settings.Channel == "beta" ? 1 : 0, 122);
        var progress = new ProgressBar { Height = 11, Minimum = 0, Maximum = 100, Value = updateProgress,
            Margin = new(0, 2, 0, 10) };
        page.Children.Add(RowOf(Field(L("Канал", "Channel"), channel), Button(L("Сохранить канал", "Save channel"), () =>
        {
            if (checkingUpdates) return;
            settings = settings with { Channel = channel.SelectedIndex == 1 ? "beta" : "stable", DeferUntil = default };
            SaveSettings();
            updater?.Dispose();
            updater = null;
            downloadedName = null;
            updateMessage = "";
            updateProgress = 0;
            ShowPage(10);
        }), AsyncButton(L("Проверить сейчас", "Check now"), () => CheckUpdatesAsync(true), true),
            Button(L("Отложить на сутки", "Defer for a day"), () =>
            {
                settings = settings with { DeferUntil = DateTimeOffset.UtcNow.AddDays(1) };
                SaveSettings();
                SetStatus(L("Автопроверка отложена на сутки.", "Automatic checks deferred for one day."));
            })));
        if (updater?.Policy is { } policy)
        {
            Paragraph($"{policy.Version} · {policy.Channel} · {updater.Source}");
            if (policy.Notes.Length > 0) page.Children.Add(Output(policy.Notes, 145));
        }
        if (updater?.Available is { } candidate)
        {
            page.Children.Add(progress);
            page.Children.Add(RowOf(AsyncButton(L("Скачать в фоне", "Download in background"), async () =>
            {
                if (checkingUpdates || updater is null) return;
                checkingUpdates = true;
                try
                {
                    await RunJobAsync(async stop =>
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                        timeout.CancelAfter(TimeSpan.FromMinutes(15));
                        await updater.DownloadAsync(pct => Dispatcher.BeginInvoke(() =>
                        {
                            updateProgress = Math.Clamp(pct, 0, 100);
                            progress.Value = updateProgress;
                        }), timeout.Token);
                        downloadedName = candidate.TargetFullRelease.FileName;
                        updateProgress = 100;
                        SetStatus(L("Пакет скачан. Можно установить после проверки.", "Package downloaded. Ready for verification and installation."));
                    });
                }
                finally
                {
                    checkingUpdates = false;
                    if (currentPage == 10) ShowPage(10);
                }
            }), Button(L("Отменить загрузку", "Cancel download"), () =>
            {
                if (checkingUpdates) active?.Cancel();
            })));
        }
        if (downloadedName is not null)
        {
            page.Children.Add(RowOf(AsyncButton(L("Установить и перезапустить", "Install and restart"), async () =>
            {
                if (checkingUpdates || updater is null || active is not null) return;
                if (MessageBox.Show(L("Установить скачанное обновление и перезапустить приложение?",
                    "Install the downloaded update and restart?"), Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                StopMonitor();
                checkingUpdates = true;
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    await updater.ApplyAsync(downloadedName, timeout.Token);
                }
                finally { checkingUpdates = false; }
            }, true)));
        }
        page.Children.Add(RowOf(Link("GitHub Releases", Program.Repository + "/releases"),
            Link("dee47.ru", "https://dee47.ru/vpn-benchmark/#windows-app")));
    }
}
