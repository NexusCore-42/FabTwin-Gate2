import { Box, BrickWall, CircleDot, Cpu, Disc3, GitFork, Layers3, Package, Route, TrainFront, Unplug, Waypoints } from "lucide-react";
import type { ObjectKind } from "../adapters/contracts";
import { statusTone, words } from "./display";

const icons = {
  equipment: Cpu, loadPort: Unplug, chamber: BrickWall, robot: Waypoints,
  oht: TrainFront, track: Route, zone: CircleDot, stocker: Layers3, buffer: Layers3,
  carrier: Box, lot: Package, wafer: Disc3, transport: Waypoints, route: GitFork, product: Box,
};

export function ObjectIcon({ kind, size = 15 }: { kind: ObjectKind; size?: number }) {
  const Icon = icons[kind];
  return <Icon size={size} strokeWidth={1.75} aria-hidden="true" />;
}

export function Status({ value }: { value: string }) {
  return <span className={`status status--${statusTone(value)}`}><i />{words(value)}</span>;
}
