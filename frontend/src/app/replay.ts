import type { ReplayKey, StudioDataset, CommitRecord } from "../adapters/contracts"

// At a virtual instant the visible state includes every committed batch at that instant.
export function committedAt(keys: ReplayKey[], time: number, sequence = Infinity): ReplayKey | undefined {
  let low = 0, high = keys.length
  while (low < high) {
    const mid = Math.floor((low + high) / 2)
    if (keys[mid].at <= time && keys[mid].sequence <= sequence) low = mid + 1
    else high = mid
  }
  return keys[low - 1]
}

export function sequenceAt(commits: CommitRecord[], time: number) {
  let low = 0, high = commits.length
  while (low < high) {
    const mid = Math.floor((low + high) / 2)
    if (commits[mid].at <= time) low = mid + 1
    else high = mid
  }
  return low
}

export function replayFrame(data: StudioDataset, time: number, exactCommit?: number) {
  const commits = data.index?.commits ?? []
  const sequence = exactCommit ?? (commits.length ? sequenceAt(commits, time) : data.scenario.commitSequence)
  if (exactCommit !== undefined) {
    if (!commits[sequence - 1]) throw new RangeError("Unknown commit")
    time = commits[sequence - 1].at
  }
  const states = new Map<string, ReplayKey>()
  for (const [id, keys] of Object.entries(data.replay)) {
    const current = committedAt(keys, time, sequence)
    if (current) states.set(id, current)
  }
  const occupied = new Map<string, string[]>()
  const processing = new Set<string>()
  for (const object of data.objects) {
    const key = states.get(object.id)
    if (object.kind === "oht" && key?.segment) {
      const segment = data.topology.segments.find(track => track.id === key.segment)
      for (const resource of [key.segment, segment?.zone]) {
        if (resource) occupied.set(resource, [...(occupied.get(resource) ?? []), object.id])
      }
    }
    if (object.kind === "chamber" && key?.status === "Processing" && object.parentId) processing.add(object.parentId)
  }
  return { time, sequence, states, occupied, processing }
}
export type ReplayFrame = ReturnType<typeof replayFrame>

export function segmentProgress(key: ReplayKey, time: number) {
  if (key.entered === undefined || key.due === undefined || key.due <= key.entered) return 0
  return Math.min(1, Math.max(0, (time - key.entered) / (key.due - key.entered)))
}

// Inspection scale: 1x advances 100 virtual microseconds per wall second.
export function clockTime(start: number, elapsedMs: number, speed: number, horizon: number) {
  return Math.min(horizon, start + Math.max(0, elapsedMs) * speed / 10)
}
