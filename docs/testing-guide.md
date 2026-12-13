# Verification tiers

Run from the repository root. The full xUnit suite spawns the CLI from its conventional build directory.

```powershell
dotnet test
npm --prefix frontend ci
npm --prefix frontend run build
npm --prefix frontend test
npm --prefix frontend run test:browser
```

Install Chrome or set FABTWIN_CHROME_PATH to a Chromium executable. The engineering browser tests require WebGL2. For the slow six-lot acceptance use a fresh output directory and an immutable Release build.

```powershell
dotnet build -c Release
./scripts/Invoke-ProductionExperiment.ps1 -Cli src/FabTwin.Cli/bin/Release/net10.0/FabTwin.Cli.dll -Scenario scenarios/acceptance/gate3b_reentrant_fab.yaml -OutputDirectory artifacts/gate3b-r/local-full -Replications 2 -PauseAt 33 -VerifyIntegrated
```

Keep the CLI and all reference files fixed through the last replay. Include failures and measurement conditions in reports.
