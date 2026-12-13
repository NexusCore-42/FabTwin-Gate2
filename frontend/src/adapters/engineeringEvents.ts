import type { CommitFact, CommitIndex } from "./contracts"

type Category = "Production" | "Equipment" | "Material" | "Transport" | "Communication" | "Job" | "Fault" | "Recovery" | "Audit"
type Severity = "Info" | "Warning" | "Error" | "Critical"

export interface EngineeringEvent {
  eventId: string
  eventType: string
  category: Category
  severity: Severity
  commitSequence: number
  factIndex: number | null
  virtualTime: number
  objectIds: string[]
  correlationId?: string
  causationId?: string
  trigger?: string
  parentCause?: string
  recoveryCaseId?: string
  reason?: string
  requiresAttention: boolean
  evidence?: CommitFact["evidence"]
}

// Explicit event names, including successful recovery transitions for context.
export const catalog = new Map<string, [Category, Severity]>([
  ["LinkFaultArmed", ["Communication","Warning"]],
  ["LinkFaultCleared", ["Communication","Info"]],
  ["LinkFaultTriggered", ["Communication","Warning"]],
  ["HostRequestTimedOut", ["Communication","Warning"]],
  ["CompletionEvidenceExpired", ["Communication","Error"]],
  ["HostJobReconciliation", ["Communication","Info"]],
  ["ReconciliationExhausted", ["Communication","Error"]],
  ["LotProductionHeld", ["Production","Error"]],
  ["LotHeld", ["Production","Warning"]],
  ["LotHoldReleased", ["Recovery","Info"]],
  ["ChamberFaultRaised", ["Equipment","Error"]],
  ["ChamberFaultCleared", ["Recovery","Info"]],
  ["ChamberWorkPaused", ["Equipment","Warning"]],
  ["ChamberWorkResumed", ["Recovery","Info"]],
  ["EquipmentFaultChanged", ["Fault","Warning"]],
  ["RobotWaferTransferPaused", ["Equipment","Warning"]],
  ["RobotWaferTransferResumed", ["Recovery","Info"]],
  ["DeviceJobWorkAborted", ["Job","Error"]],
  ["E84RecoveryRequired", ["Transport","Error"]],
  ["FleetRecoveryRequired", ["Transport","Error"]],
  ["FleetTransportResumed", ["Recovery","Info"]],
  ["RecoveryCaseOpened", ["Recovery","Warning"]],
  ["RecoveryCaseChanged", ["Recovery","Info"]],
  ["RecoveryCaseClosed", ["Recovery","Info"]],
  ["InvariantViolation", ["Audit","Critical"]],
])
const modules = new Map<string, Category>([
  ["equipment","Equipment"], ["eap","Communication"], ["material","Material"],
  ["mes","Production"], ["mcs","Transport"], ["amhs","Transport"], ["fleet","Transport"],
])

export function engineeringEvents(index: CommitIndex) {
  const events: EngineeringEvent[] = []
  const transactions = new Map(index.transactions.map(t => [t.sequence + "/" + t.factIndex, t]))
  index.commits.forEach((commit, i) => {
    const commitSequence = i + 1
    const common = { commitSequence, virtualTime:commit.at, parentCause:commit.parentCause, trigger:commit.eventId }
    if (commit.outcome === "Rejected") events.push({
      ...common, eventId:"command/" + commitSequence, eventType:commit.command ?? "Rejected command",
      category:"Audit", severity:"Warning", factIndex:null, requiresAttention:true,
      reason:commit.reason, objectIds:[],
    })
    commit.facts.forEach((fact, factIndex) => {
      const coordinate = commitSequence + "/" + factIndex
      const tx = transactions.get(coordinate)
      const evidence = tx ? { ...fact.evidence, equipment:tx.request.equipment?.value,
        requestIds:[tx.request.requestId] } : fact.evidence
      const [category, level] = catalog.get(fact.type) ?? [modules.get(fact.module) ?? "Audit", "Info"]
      const severity = evidence?.status === "ManualDisposition" ||
        (evidence?.status === "AwaitingDisposition" && fact.type !== "RecoveryCaseOpened") ||
        evidence?.status === "ManualDispositionRequired" || evidence?.status === "Failed" ? "Error" :
        tx?.state === "Rejected" ? "Warning" : level
      const objectIds = [fact.subject, evidence?.lot, evidence?.equipment, evidence?.carrier,
        evidence?.visit, evidence?.controlJob, evidence?.processJob, ...evidence?.wafers ?? []]
      events.push({
        ...common, eventId:"fact/" + coordinate, eventType:fact.type, category, severity, factIndex,
        requiresAttention:severity !== "Info", evidence, recoveryCaseId:evidence?.caseId,
        objectIds:[...new Set(objectIds.filter((id): id is string => !!id))],
        correlationId:fact.correlationId, causationId:fact.causationId, reason:fact.reason || tx?.response?.reason,
      })
    })
  })
  return events
}

export function incidents(events: EngineeringEvent[]) {
  return events.filter(e => e.requiresAttention || catalog.has(e.eventType))
}

export function caseSummary(events: EngineeringEvent[], cursor: number) {
  const cases = new Map<string, EngineeringEvent>()
  for (const e of events) {
    const id = e.recoveryCaseId
    if (!id || e.commitSequence > cursor || !e.evidence?.status || e.category !== "Recovery") continue
    if ((cases.get(id)?.evidence?.version ?? 0) <= (e.evidence.version ?? 0)) cases.set(id, e)
  }
  const counts = { Active:0, Investigating:0, Awaiting:0, Resolved:0 }
  for (const e of cases.values()) {
    const state = e.evidence!.status
    if (state === "Resolved" || state === "Closed") counts.Resolved++
    else {
      counts.Active++
      if (state === "Investigating" || state === "Verifying") counts.Investigating++
      if (state === "AwaitingEvidence" || state === "AwaitingDisposition") counts.Awaiting++
    }
  }
  return counts
}

// Distinguish a recorded parent from facts merely sharing a business identifier.
export function evidenceTrace(events: EngineeringEvent[], selected: EngineeringEvent) {
  const parents = new Set([selected.parentCause, selected.causationId].filter(Boolean))
  const requests = new Set(selected.evidence?.requestIds)
  const result: { event:EngineeringEvent; link:string }[] = []
  for (let i = events.indexOf(selected) - 1; i >= 0; --i) {
    const e = events[i]
    const parent = parents.has(e.eventId) || (e.trigger && parents.has(e.trigger))
    if (parent && e.parentCause) parents.add(e.parentCause)
    const link = parent ? "Recorded parent" :
      e.recoveryCaseId && e.recoveryCaseId === selected.recoveryCaseId ? "Same case" :
      e.evidence?.requestIds?.some(id => requests.has(id)) ? "Same request" :
      e.correlationId && e.correlationId === selected.correlationId ? "Same correlation" : undefined
    if (link) result.push({ event:e, link })
  }
  return result.reverse()
}
