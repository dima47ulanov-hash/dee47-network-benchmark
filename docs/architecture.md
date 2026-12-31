# Architecture

```mermaid
flowchart LR
  UI[WPF desktop] --> Core[Local probes and metrics]
  UI --> Windows[IP Helper and optional ETW]
  UI --> Data[Local JSON and CSV]
  UI --> Verify[Signed policy and artifact verification]
  Verify --> VP[Velopack]
  Actions[Tagged GitHub Actions] --> Releases[GitHub Releases]
  Releases --> Mirror[Unprivileged verified pull]
  Mirror --> Site[Existing nginx server]
  UI --> Feedback[Explicit feedback submission]
  Feedback --> Queue[Private moderation directory]
```

- **Core** has protocol measurements, pacing, cancellation, statistics, comparison, exchange and release verification. It has no GUI or OS shell dependency.
- **App** is WPF on .NET 10 LTS. Windows APIs provide process socket tables and optional ETW. WPF keeps the UI Windows-native with no browser runtime. UI strings, graphs and native theme handling share the desktop process.
- **Catalog** is seed JSON. A locally edited copy overrides the packaged file. Web VPN Benchmark endpoints are re-used. JSON exports from web method version 2 import with their transport mode and cache-busting settings. Imported web runs compare only with web runs. The public IP in the web export is discarded.
- **Local data** uses a per-user folder outside the Velopack application directory. One desktop process per Windows user writes history and settings atomically.
- **Release** uses a pinned P-256 public key, signed time-limited channel policies, persistent per-channel monotonic serial tracking, HTTPS and SHA-256 asset verification. Velopack handles package application. Application startup does not auto-apply a pending package. User confirmation rechecks authorization.
- **Deployment** uses a pull agent with public read-only GitHub access. It can write only release files and has no access to signing keys. The feedback process has a separate account and private spool.

## Windows support

The target is Windows x64, Windows 10 22H2 or Windows 11. .NET 10 is self-contained in published packages. Windows platform testing details are tracked in release notes and the test report.
