# Browser performance baseline

Local production preview served the checked-in integrated projection. Chrome used ANGLE with the SwiftShader software Vulkan driver. Each cell below represents one fresh browser at the stated viewport. Ready time is elapsed navigation time when the harness observed the workspace, including an actual draw for M2. It includes harness overhead.

| Stage | Browser viewport | Navigation load | Workspace ready | Resource Timing transfer | Checks passed |
| --- | --- | ---: | ---: | ---: | ---: |
| M1 | 1440 × 900 | 71.8 ms | 239.4 ms | 250,106 B | 9 |
| M1 | 1920 × 1080 | 74.2 ms | 282.1 ms | 250,106 B | 9 |
| M2 | 1440 × 900 | 75.7 ms | 2,427.1 ms | 399,547 B | 13 |
| M2 | 1920 × 1080 | 68.9 ms | 2,197.5 ms | 399,547 B | 13 |

The initial M2 scene drew 154,668 triangles in 792 calls at both sizes. The canvas measured 868 × 447 and 1288 × 627 respectively. Software-rendered capture produced four driver warnings about ReadPixels stalls at each size. The harness recorded zero console errors. Sustained frame rate, hardware GPU timings and WAN load time remain unmeasured.

Vite built a 241.39 kB application JavaScript chunk (75.19 kB gzip) and a 569.38 kB lazy WebGL chunk (146.61 kB gzip). The latter triggers the default 500 kB build advisory. The checked-in dataset loads separately. Review draw-call cost and chunk size when larger scenes or playback arrive.

The browser evidence includes timings, screenshot hashes and console messages for [M1](screenshots/m1-browser-verification.json) and [M2](screenshots/m2-browser-verification.json).
