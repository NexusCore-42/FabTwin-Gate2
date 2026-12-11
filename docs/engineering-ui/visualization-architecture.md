# Workspace 3D architecture

The Workspace renders the terminal state of the archived Gate 3B integrated run. Schematic distances and dimensions serve navigation only. Travel time, custody and equipment status come from the archive. Selecting a historical Fact changes the evidence panel and selection. The geometry continues to show the terminal state.

| Component | Responsibility |
| --- | --- |
| `src/app/WorkspaceViewport.tsx` | Loads the WebGL view on demand and passes the shared object selection. |
| `src/visualization/layout.ts` | Maps topology, equipment docks and physical holders to schematic anchors. Lots and wafers can be located through their holders. |
| `src/visualization/models.ts` | Builds procedural geometry for the fab and its equipment. |
| `src/visualization/scene.ts` | Creates the Three.js scene, projects labels, handles picking, controls the camera and releases rendering resources. |
| `src/visualization/FabViewport.tsx` | Connects selection, focus, layer visibility, fullscreen and WebGL availability to React. |

Files in the table are relative to `frontend/`. The archived topology has 11 directed segments and nine equipment docks. The seven visibility controls cover the structure, equipment, load ports, tracks, vehicles, FOUPs and control zones. Isometric, perspective, top and front presets complement orbit, pan, zoom and selection focus.

The tree, inspector and viewport share one selection ID. Route definitions have no physical anchor. The archive remains readable through the tree and evidence panels when WebGL is unavailable. The procedural scene provides a schematic of the archived layout. Calibrated plant coordinates, CAD imports and time-dependent poses remain future work.
