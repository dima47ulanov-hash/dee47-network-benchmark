# dee47 Network Benchmark

[Русский](README.ru.md) · [Download for Windows](https://dee47.ru/vpn-benchmark/#windows-app) · [GitHub Releases](https://github.com/dima47ulanov-hash/dee47-network-benchmark/releases)

Local network diagnostics, repeatable VPN comparisons, and process network monitoring for Windows 10 22H2 and Windows 11 x64. Compatible Windows builds can launch the self-contained installer or portable package.

A speed test measures throughput to a measurement endpoint. This app also measures access to individual services, differences between protocols, and what the Windows network stack observes for a selected process. Switch VPNs in your existing client and label each run. See the [methodology](docs/methodology.md) for a repeatable comparison.

## Build and test

On Windows with the .NET 10 SDK and PowerShell 7:

```powershell
dotnet build src/App/App.csproj -c Release -r win-x64
dotnet run --project tests/Checks/Checks.csproj -c Release
dotnet run --project src/App/App.csproj
```

Local results, settings and session metadata use `%LOCALAPPDATA%\dee47\NetworkBenchmark`. To keep separate portable data, launch with `--data-dir <absolute directory>`. For per-process UDP peers and byte counters, start network ETW explicitly. The app can request Windows elevation when there is no active test or session.

## Project

[Methodology](docs/methodology.md) · [Architecture](docs/architecture.md) · [Releases and operations](docs/releases.md) · [Roadmap](docs/roadmap.md) · [Security](SECURITY.md) · [MIT](LICENSE)
