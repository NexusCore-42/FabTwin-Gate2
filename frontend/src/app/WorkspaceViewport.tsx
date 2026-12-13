import { lazy, Suspense } from "react";
import type { StudioDataset } from "../adapters/contracts";

const FabViewport = lazy(() => import("../visualization/FabViewport"));

interface ViewportProps {
  follow?: boolean;
  frame: import('./replay').ReplayFrame;
  data: StudioDataset;
  selectedId?: string;
  focusRequest?: number;
  onSelect: (id: string) => void;
}

export function WorkspaceViewport(props: ViewportProps) {
  return <Suspense fallback={<div className="viewport-loading" role="status">Loading Fab geometry…</div>}>
    <FabViewport {...props} />
  </Suspense>;
}
