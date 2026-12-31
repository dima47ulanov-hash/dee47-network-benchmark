using System.Diagnostics;
using System.Text.Json;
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
                uptimeMs = (DateTime.Now - self.StartTime).TotalMilliseconds
            });
        }
        finally { settings = original with { Tray = false }; Exit(); }
    }
}
