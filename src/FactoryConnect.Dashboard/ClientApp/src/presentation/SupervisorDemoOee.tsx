import { useEffect, useState } from "react";
import { loadActivityReport } from "../application/machine-activity-report.ts";
import type { ShiftPerformanceMachine, ShiftPerformanceShift } from "./shift-performance-model.ts";

export function SupervisorDemoOee({ machine, occurrence }: { readonly machine: ShiftPerformanceMachine; readonly occurrence: ShiftPerformanceShift }) {
  const [result, setResult] = useState<{ availability: number | null; performance: number | null; quality: number | null; oee: number | null } | null>(null);
  const [message, setMessage] = useState("");
  const [refresh, setRefresh] = useState(0);
  useEffect(() => {
    if (!refresh) return;
    const controller = new AbortController();
    setResult(null);
    setMessage("Loading demonstration evidence…");
    const shift = occurrence.shift;
    const params = new URLSearchParams({ assignmentId: shift.shiftScheduleAssignmentId, shiftId: shift.shiftId,
      shiftStartsAtUtc: shift.startsAtUtc, shiftEndsAtUtc: shift.endsAtUtc });
    async function load() {
      const response = await fetch(`/api/supervisor/v1/machines/${encodeURIComponent(machine.machineId)}/approved-demo-evidence?${params}`, { signal: controller.signal, cache: "no-store" });
      if (!response.ok) throw new Error("Demo evidence unavailable or disabled.");
      const body = await response.json();
      if (body.status !== "supervisor-approved-demo-evidence") throw new Error("No single approved production entry for this closed shift.");
      const e = body.evidence;
      if (!e || !Number.isSafeInteger(e.goodQuantity) || !Number.isSafeInteger(e.rejectedQuantity) ||
          e.goodQuantity < 0 || e.rejectedQuantity < 0 || !Number.isSafeInteger(e.goodQuantity + e.rejectedQuantity))
        throw new Error("Invalid production quantities.");
      const total = e.goodQuantity + e.rejectedQuantity;
      const quality = total > 0 ? e.goodQuantity / total : null;
      const a = occurrence.availability;
      const av = a.state === "calculated" && a.unit === "Ratio" ? Number(a.value) : NaN;
      const availability = Number.isFinite(av) && av >= 0 && av <= 1 ? av : null;
      const activity = await loadActivityReport(machine.machineId, { fromInclusive: shift.startsAtUtc, toExclusive: shift.endsAtUtc }, controller.signal);
      const running = (activity.totals.find(t => t.state === "running")?.durationTicks ?? 0) / 10000000;
      const complete = activity.unrepresentedTicks === 0 && activity.totals.every(t => t.state !== "unknown" && t.state !== "offline" || t.durationTicks === 0);
      const ideal = e.idealProductionSeconds;
      const performance = complete && running > 0 && typeof ideal === "number" && Number.isFinite(ideal) && ideal >= 0 ? ideal / running : null;
      const oee = availability !== null && performance !== null && quality !== null ? availability * performance * quality : null;
      if (!controller.signal.aborted) { setResult({ availability, performance, quality, oee }); setMessage(""); }
    }
    void load().catch((error: unknown) => { if (!controller.signal.aborted) setMessage(error instanceof Error ? error.message : "Demo evidence unavailable."); });
    return () => controller.abort();
  }, [machine.machineId, occurrence, refresh]);
  return <section className="supervisor-detail" aria-label="Supervisor approved demo OEE">
    <h2>Supervisor-approved OEE demonstration</h2>
    <p>Preview only: uses reported Availability, full-shift running time and supervisor-approved quantities. Planned breaks are not separately removed from running time. Independent reads are not a canonical OEE publication.</p>
    <button type="button" onClick={() => setRefresh(n => n + 1)}>Calculate demo OEE</button>
    {message && <p role="status">{message}</p>}
    {result && <dl>{(["availability", "performance", "quality", "oee"] as const).map(key =>
      <div key={key}><dt>{key === "oee" ? "OEE" : key[0]!.toUpperCase() + key.slice(1)}</dt><dd>{result[key] === null ? "Unavailable" : (result[key] * 100).toFixed(2) + "%"}</dd></div>)}</dl>}
  </section>;
}
