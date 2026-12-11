import type { ObjectKind, PropertyValue } from "../adapters/contracts";

export const kindLabels: Record<ObjectKind, string> = {
  equipment: "Equipment", loadPort: "Load port", chamber: "Chamber", robot: "Robot",
  oht: "OHT", track: "Track segment", zone: "Control zone", stocker: "Stocker",
  buffer: "Buffer", carrier: "Carrier", lot: "Lot", wafer: "Wafer",
  transport: "Transport order", route: "Route", product: "Product",
};

const numbers = new Intl.NumberFormat("en-US", { maximumFractionDigits: 2 });

export function formatNumber(value: number) {
  return numbers.format(value);
}

export function timeLabel(value: number | undefined) {
  return value === undefined ? "N/A" : `${formatNumber(value)} µs`;
}

export function words(value: string) {
  const title = value.replace(/([a-z\d])([A-Z])/g, "$1 $2").replace(/[-_]/g, " ");
  return title.charAt(0).toUpperCase() + title.slice(1);
}

export function propertyLabel(key: string) {
  return words(key.replace(/Microseconds$/, " (µs)").replace(/Id$/, " ID"));
}

export function propertyValue(value: PropertyValue): string {
  return value === null ? "N/A" : typeof value === "number" ? formatNumber(value)
    : typeof value === "boolean" ? (value ? "Yes" : "No") : value;
}

export function statusTone(status: string) {
  if (/fault|failed|deadlock|aborted/i.test(status)) return "critical";
  if (/hold|wait|block|recover|setup|pause/i.test(status)) return "warning";
  if (/ready|completed|available|verified|pass/i.test(status)) return "success";
  if (/process|mov|transit|load|run/i.test(status)) return "info";
  return "neutral";
}
