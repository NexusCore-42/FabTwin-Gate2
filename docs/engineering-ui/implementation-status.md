# Studio engineering review

| Milestone | Delivered evidence |
| --- | --- |
| M0 | Gate 3B baseline at `bdeb067`. All 231 .NET tests passed. The single-lot CLI run and replay agreed. See [repository audit](repository-audit.md). |
| M1 | Ten navigable module entries, searchable object tree, shared inspector, collapsible panels, adjustable timeline, event evidence and checked-in archive adapter. See [Chrome checks and captures](screenshots/m1-browser-verification.json). |
| M2 foundation | Interactive WebGL scene, physical-holder focus, object picking, four camera views, orbit, pan, zoom, seven layers and fullscreen. See [scene architecture](visualization-architecture.md) and [browser evidence](screenshots/m2-browser-verification.json). |

## Run locally

From the repository root, with Node 22.18 or later and npm installed, run

```sh
cd frontend
npm ci
npm test
npm run build
npm run preview -- --port 4183 --strictPort
```

Open <http://127.0.0.1:4183/>. With the preview still running, use a second terminal in `frontend` to run `npm run test:browser -- --stage m2 --url http://127.0.0.1:4183/`. The Chrome capture harness writes its report and PNG files under `docs/engineering-ui/screenshots/`. See [testing strategy](testing-strategy.md) for prerequisites.

## Review boundary

The UI derives its 363 objects, 270 sampled Facts and 3,061 intervals from the integrated run. The timeline preserves original Fact coordinates. M3 playback, pause, speed and time-dependent scene reconstruction remain pending human review. Live runtime commands, connections and reconnection, editable layouts, detailed process and dispatch tools, what-if forks and report exports remain later milestones. The current module entries expose archive evidence where available.

The two browser sizes, WebGL measurements and production bundle sizes are recorded in the [performance report](performance-report.md).
