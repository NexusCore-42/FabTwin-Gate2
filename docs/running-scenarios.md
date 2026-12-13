# Running scenarios

After building from the repository root, try a checkpoint inside a single-lot run.

```powershell
$scenario = 'scenarios/acceptance/gate3b_single_lot.yaml'
$cli = 'src/FabTwin.Cli/bin/Debug/net10.0/FabTwin.Cli.dll'
dotnet $cli gate3b-pause $scenario partial.jsonl --until 44 partial.snapshot
dotnet $cli gate3b-resume $scenario partial.jsonl partial.snapshot
dotnet $cli gate3b-replay partial.jsonl
```

A pause consumes eligible events through the requested bound. Resume needs the matching scenario, snapshot and journal prefix. For event-count stepping replace gate3b-pause and --until 44 with gate3b-step and --count 20. Use new output paths. [Carrier scenarios](gate3b-r/10_MATERIAL_OBSERVATION.md) and [routing policies](gate3b-r/24_ROUTING_AND_RESOURCE_DIAGNOSTICS.md) specify optional YAML settings.
