# Contributing

Open an issue for a reproducible problem or a discussion for a design question. Include the app version, Windows version, measurement method, and a public reproduction endpoint where appropriate. Redact network addresses and labels when they are private.

Build on Windows with .NET 10. Run `dotnet run --project tests/Checks/Checks.csproj -c Release`. Test UI changes in Russian and English, light and dark. Keep network tests bounded and use loopback fixtures for automated tests. Never add mock measurements to production views.

Use focused commits and check documentation when changes affect measurement semantics. Packaging runs only through the release workflow.
