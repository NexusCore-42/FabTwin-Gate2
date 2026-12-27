# Local setup

Use .NET SDK 11.0.101 or a newer 11.0.1xx patch (see global.json), Node 22.18 or newer, npm, and PowerShell 7. From the repository root run

```powershell
./scripts/Start-FabTwin.ps1
```

Open [Live Studio](http://127.0.0.1:7319/live). Select **My first wafer lot** and **Create session**. Use **Create Lot** to create LAB-001 with product-a, route-a and foup-a. Select the lot in the tree, release it, set the speed to 0.5× and click **Run**. The two wafers return to slots 5 and 7.

Use **Pause** and **Save** to keep a checkpoint. Closing the tab leaves the simulation server running. Unsaved sessions will be lost on server shutdown. To shut down, run `./scripts/Stop-FabTwin.ps1`. After restarting, restore the saved checkpoint into a new session.

## Optional CLI and offline viewer

These commands run a CLI experiment and open the separate archived viewer.

```powershell
dotnet build
dotnet run --no-build --project src/FabTwin.Cli -- gate3b-run scenarios/acceptance/gate3b_single_lot.yaml sample.jsonl
dotnet run --no-build --project src/FabTwin.Cli -- gate3b-replay sample.jsonl
npm --prefix frontend ci
npm --prefix frontend run dev
```

Choose a fresh journal path on subsequent runs. Compare the two summaries. Studio loads a separate checked-in integrated archive. Open the local URL printed by Vite.
