# dee47 Network Benchmark

[English](README.md) · [Скачать для Windows](https://dee47.ru/vpn-benchmark/#windows-app) · [Релизы GitHub](https://github.com/dima47ulanov-hash/dee47-network-benchmark/releases)

Диагностика сети, сравнение VPN и мониторинг соединений процессов на Windows 10 22H2 и Windows 11 x64. В установщик и portable включена среда .NET.

Обычный Speedtest измеряет пропускную способность до своей точки. Это приложение дополнительно проверяет отдельные ресурсы разными методами и показывает доступные сетевые данные выбранного процесса. Переключайте VPN в своём клиенте и подписывайте каждый тест. [Методология](docs/methodology.ru.md) описывает, как делать сопоставимые замеры.

## Сборка и тестирование

На Windows с .NET 10 SDK и PowerShell 7:

```powershell
dotnet build src/App/App.csproj -c Release -r win-x64
dotnet run --project tests/Checks/Checks.csproj -c Release
dotnet run --project src/App/App.csproj
```

История, настройки и метаданные сессий хранятся в `%LOCALAPPDATA%\dee47\NetworkBenchmark`. Чтобы хранить данные portable отдельно, запустите программу с аргументом `--data-dir <абсолютный путь>`. Для удалённых UDP-адресов и счётчиков байтов явно включите захват сетевых событий ETW. При необходимости приложение предложит запросить права Windows.

## Документация

[Методология](docs/methodology.ru.md) · [Архитектура](docs/architecture.md) · [Выпуск и сопровождение](docs/releases.md) · [Дорожная карта](docs/roadmap.md) · [Безопасность](SECURITY.md) · [MIT](LICENSE)
