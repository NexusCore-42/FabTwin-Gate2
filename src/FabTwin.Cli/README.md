# FabTwin Gate 1 runner

From the repository root, run the synthetic acceptance scenario and inspect its committed state.

    dotnet run --project src/FabTwin.Cli -- run scenarios/acceptance/gate1.yaml gate1.jsonl --snapshot gate1.snapshot
    dotnet run --project src/FabTwin.Cli -- replay gate1.jsonl
    dotnet run --project src/FabTwin.Cli -- verify scenarios/acceptance/gate1.yaml gate1.jsonl

To split the same scenario at an event boundary and compare the verified journals, use fresh output paths.

    dotnet run --project src/FabTwin.Cli -- run scenarios/acceptance/gate1.yaml resumed.jsonl --until 5 --snapshot split.snapshot
    dotnet run --project src/FabTwin.Cli -- resume scenarios/acceptance/gate1.yaml resumed.jsonl split.snapshot
    dotnet run --project src/FabTwin.Cli -- compare gate1.jsonl resumed.jsonl

Run and resume require new snapshot output paths. Resume accepts a matching journal with an optional snapshot. With a snapshot it restores any later valid commits. Without one it reconstructs the resumable state from the journal, including after an interrupted first run. A cutoff between events records a clock advance and can cause two otherwise equivalent journals to differ. A successful run prints one JSON summary on standard output. The summary includes commit and clock positions, state and checkpoint hashes, journal hash, and pending event count. The optional --telemetry flag prints committed Fact batches to standard error. Compare reports the first divergent commit and exits with code 3 for a mismatch.

## Scenario configuration

The Gate 1 loader reads a bounded YAML block schema. It accepts a top-level mapping, a sequence of command mappings, a single optional document marker pair, blank lines, comments, plain strings, single-quoted strings, and double-quoted strings with JSON-compatible escapes. It validates before creating the journal. Unknown keys, duplicate keys and IDs, out-of-range numbers, misplaced indentation, and unsupported constructs such as anchors, tags, flow collections other than the empty command sequence, or multiline scalars produce an error.

| Field | Meaning |
| --- | --- |
| schemaVersion | Required integer 1. |
| seed | Required decimal unsigned 64-bit integer. |
| untilMicroseconds | Required nonnegative integer default stop time. |
| maxEventsPerTime | Positive 32-bit integer, defaults to 100,000. |
| maxDelta | Nonnegative 32-bit integer, defaults to 1,024. Zero allows only the initial same-time delta. |
| commands | Required sequence, or empty square brackets. Commands use declaration order for input admission. |
| id | Unique command identifier using ASCII letters, digits, dots, underscores or hyphens. |
| atMicroseconds | Required nonnegative integer due time. Commands beyond the stop time remain pending. |
| phase | Required completion, availability, or domain. |
| message | Required nonempty text captured as a synthetic fact. |
| then | Optional text recorded by a child command in the next same-time delta. |
| randomStream | Optional named deterministic random stream for a sample recorded with the fact. |

The runner's only registered handler is a synthetic acceptance handler. It records messages, optionally samples a deterministic random stream, and can schedule a same-time follow-up. Its state is reconstructed exclusively from committed facts.

## Gate 2 virtual equipment

From the repository root, run the chamber fault fixture and rebuild the same committed state. Use a fresh output path for each run.

    dotnet run --project src/FabTwin.Cli -- gate2-run configs/scenarios/gate2_chamber_fault.yaml chamber-fault.jsonl
    dotnet run --project src/FabTwin.Cli -- gate2-replay chamber-fault.jsonl

The Gate 2 loader uses schema version 2 with the same clock, seed and work-limit fields. The equipment, carrierPositions, carriers, wafers and commands sections are lists of mappings. Equipment entries declare chambers, loadPorts, robots, modules and recipeIds as single-line JSON-compatible YAML flow values. Capacities generate the corresponding legal wafer locations. Declare each lawful carrier position explicitly in carrierPositions. Initial locations may be sparse and are checked before the journal is created.

Each configured command specifies an id, atMicroseconds, phase, type, target and a JSON-compatible payload. The payload follows the typed contract's camelCase field names. The runner seeds Material and Equipment at time zero before the scenario's commands. It reports a terminal status, rejected command count, material counts and canonical state and journal hashes. A completed run exits with code 0. An incomplete or failed scenario returns code 4, and configuration or log errors return code 1.
