# FabTwin

FabTwin is a deterministic discrete-event model of a 300 mm semiconductor fab. A production run connects MES visits, FIFO dispatch, MCS orders, shared OHT tracks, equipment jobs, host observations and wafer custody. Studio inspects committed evidence in a browser.

## Start Live Studio

From the repository root in PowerShell 7, run `./scripts/Start-FabTwin.ps1` and open [Live Studio](http://127.0.0.1:7319/live). Choose **Single lot · automated**, click **Create session**, select **0.5×** and click **Run**. Pause and save a checkpoint before stopping the server. Use `./scripts/Stop-FabTwin.ps1` to shut down.

See the [local setup](docs/getting-started.md), [中文操作指南](docs/gate3c/51_DEMONSTRATION_GUIDE.md), [scenario catalog](docs/gate3c/50_SCENARIO_CATALOG.md) and [Gate 3C limitations](docs/gate3c/63_INDEPENDENT_ACCEPTANCE.md). For offline work see [CLI scenarios](docs/running-scenarios.md), [archive inspection](docs/engineering-workbench-guide.md), [architecture](docs/architecture-overview.md) and [verification](docs/testing-guide.md).

Live sessions, test logs and locally generated verification files under `artifacts/gate3b-r*` and `artifacts/gate3c` stay on your machine. Historical reports can refer to these local files.

The supplied microsecond timings are synthetic teaching inputs. Capacity prediction requires calibrated equipment distributions, availability records, independent holdout data and an error budget. Communication models represent simulated behavior. Protocol conformance is unverified.

License selection is pending.
