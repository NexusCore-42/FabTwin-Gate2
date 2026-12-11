export interface Selection {
  ids: string[];
  current?: string;
}

export function selectObject(selection: Selection, id: string, additive = false): Selection {
  if (!additive) return { ids: [id], current: id };
  if (selection.ids.includes(id)) {
    const ids = selection.ids.filter(value => value !== id);
    return { ids, current: selection.current === id ? ids.at(-1) : selection.current };
  }
  return { ids: [...selection.ids, id], current: id };
}

export function parseRoute<T extends string>(hash: string, routes: readonly T[], fallback: T): T {
  const name = hash.replace(/^#\/?/, "").split(/[?\/]/, 1)[0];
  return routes.find(route => route === name) ?? fallback;
}

export function clampTimelineHeight(height: number, screenHeight: number): number {
  return Math.min(Math.max(160, height), Math.max(160, Math.min(430, screenHeight - 420)));
}
