import { useEffect, useState } from "react";
import { calculateDemoPerformance } from "./supervisor-demo-calculation.ts";
import type { ShiftPerformanceMachine, ShiftPerformanceShift } from "./shift-performance-model.ts";

function validSeconds(value: unknown): number | null {
  return typeof value === "number" && Number.isFinite(value) && value >= 0 ? value : null;
}

type PreviewProps = { readonly machine: ShiftPerformanceMachine; readonly occurrence: ShiftPerformanceShift };

export function SupervisorDemoOee(props: PreviewProps) {
  const { occurrence } = props;
  const canonical = occurrence.sourceRevision !== null &&
    [occurrence.availability, occurrence.performance, occurrence.quality, occurrence.oee].every(metric =>
      metric?.state === "calculated" && metric.unit.toLowerCase() === "ratio" &&
      Number.isFinite(Number(metric.value)));
  return canonical ? null : <PendingShiftOeePreview {...props} />;
}

function PendingShiftOeePreview({ machine, occurrence }: PreviewProps) {
  const [result, setResult] = useState<{ availability: number | null; performance: number | null; quality: number | null; oee: number | null; good: number; rejected: number; actual: number | null; planned: number | null; ideal: number | null; cycle: number | null; published: boolean } | null>(null);
  const [message, setMessage] = useState("");
  const [refresh, setRefresh] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    setResult(null);
    setMessage("Loading shift OEE preview…");
    const shift = occurrence.shift;
    const revision = occurrence.sourceRevision;
    if (!revision) { setMessage("No reporting revision for this shift."); return; }
    if (revision.machineId.toLowerCase() !== machine.machineId.toLowerCase() || revision.streamKey !== "metric-inputs") {
      setMessage("Reporting revision does not match the selected machine input stream."); return;
    }
    const params = new URLSearchParams({ assignmentId: shift.shiftScheduleAssignmentId, shiftId: shift.shiftId,
      shiftStartsAtUtc: shift.startsAtUtc, shiftEndsAtUtc: shift.endsAtUtc,
      siteId: machine.siteId, processorId: revision.processorId, position: String(revision.position) });
    async function load() {
      const response = await fetch(`/api/supervisor/v1/machines/${encodeURIComponent(machine.machineId)}/approved-demo-evidence?${params}`, { signal: controller.signal, cache: "no-store" });
      if (!response.ok) throw new Error("Shift OEE preview unavailable.");
      const body = await response.json();
      if (body.status !== "supervisor-approved-demo-evidence") throw new Error("No single approved production entry for this closed shift.");
      const e = body.evidence;
      if (!e || !Number.isSafeInteger(e.goodQuantity) || !Number.isSafeInteger(e.rejectedQuantity) ||
          e.goodQuantity < 0 || e.rejectedQuantity < 0 || !Number.isSafeInteger(e.goodQuantity + e.rejectedQuantity))
        throw new Error("Invalid production quantities.");
      const total = e.goodQuantity + e.rejectedQuantity;
      const quality = total > 0 ? e.goodQuantity / total : null;
      const a = occurrence.availability;
      const av = a.state === "calculated" && a.unit.toLowerCase() === "ratio" ? Number(a.value) : NaN;
      const availability = Number.isFinite(av) && av >= 0 && av <= 1 ? av : null;
      const { performance, oee } = calculateDemoPerformance(availability, quality,
        body.actualProductionSeconds, body.plannedOperatingSeconds, e.idealProductionSeconds);
      if (!controller.signal.aborted) { setResult({ availability, performance, quality, oee, good: e.goodQuantity, rejected: e.rejectedQuantity, actual: validSeconds(body.actualProductionSeconds), planned: validSeconds(body.plannedOperatingSeconds), ideal: validSeconds(e.idealProductionSeconds), cycle: validSeconds(e.idealCycleSeconds), published: body.evidenceSource === "completed-publication" }); setMessage(""); }
    }
    void load().catch((error: unknown) => { if (!controller.signal.aborted) setMessage(error instanceof Error ? error.message : "Shift OEE preview unavailable."); });
    return () => controller.abort();
  }, [machine.machineId, machine.siteId, machine.processorId, occurrence, refresh]);
  return <section className="supervisor-detail" aria-label="Supervisor approved demo OEE">
    <h2>Shift OEE preview</h2>
    <p>Preview only: reported Availability, revision-pinned production time and supervisor-approved quantities. Missing or conflicting evidence remains unavailable. Independent reads are not a canonical OEE publication.</p>
    <button type="button" onClick={() => setRefresh(n => n + 1)}>Refresh OEE preview</button>
    {message && <p role="status">{message}</p>}
    {result && <p role="status">{result.published ? "Production accepted · reporting calculation preview" : "Approved production · awaiting accepted publication"}</p>}
    {result && <dl style={{display:"grid",gridTemplateColumns:"repeat(auto-fit,minmax(min(100%,180px),1fr))",gap:"12px"}}>{(["availability", "performance", "quality", "oee"] as const).map(key =>
      <div key={key} style={{border:"1px solid #94a3b8",borderRadius:"8px",padding:"16px",minWidth:0}}><dt>{key === "oee" ? "OEE" : key[0]!.toUpperCase() + key.slice(1)}</dt><dd style={{fontSize:"1.65rem",fontWeight:700,margin:"8px 0 0"}}>{result[key] === null ? "Unavailable" : (result[key] * 100).toFixed(2) + "%"}</dd></div>)}</dl>}
    {result && <section aria-label="Demonstration OEE component chart">
      <h3>Demonstration OEE components</h3>
      <p>Supervisor-approved preview only. Unavailable or out-of-range ratios are not plotted; reported values remain visible in the cards.</p>
      {(["availability", "performance", "quality", "oee"] as const).map(key => {
        const value = result[key];
        const label = key === "oee" ? "OEE" : key[0]!.toUpperCase() + key.slice(1);
        const valid = value !== null && Number.isFinite(value) && value >= 0 && value <= 1;
        return <div key={key} style={{display:"grid",gridTemplateColumns:"minmax(7rem,1fr) minmax(8rem,3fr) auto",gap:"0.75rem",alignItems:"center",marginBottom:"0.5rem"}}>
          <span>{label}</span>
          {valid ? <progress max={1} value={value} aria-label={label + " demonstration ratio"} style={{width:"100%"}} /> : <span>{value === null ? "Unavailable" : "Outside chart range"}</span>}
          <span>{value === null ? "—" : (value * 100).toFixed(2) + "%"}</span>
        </div>;
      })}
    </section>}
    {result && <details className="performance-evidence"><summary>Calculation inputs</summary><dl style={{display:"grid",gridTemplateColumns:"repeat(auto-fit,minmax(min(100%,220px),1fr))",gap:"12px"}}>
      <div><dt>Effective ideal cycle</dt><dd>{result.cycle === null ? "Unavailable" : `${result.cycle} seconds/piece`}</dd></div>
      <div><dt>Planned operating time</dt><dd>{result.planned === null ? "Unavailable" : `${result.planned} seconds`}</dd></div>
      <div><dt>Actual production time</dt><dd>{result.actual === null ? "Unavailable" : `${result.actual} seconds`}</dd></div>
      <div><dt>Ideal production time</dt><dd>{result.ideal === null ? "Unavailable" : `${result.ideal} seconds`}</dd></div>
      <div><dt>Good quantity</dt><dd>{result.good}</dd></div>
      <div><dt>Rejected quantity</dt><dd>{result.rejected}</dd></div>
      <div><dt>Total quantity</dt><dd>{result.good + result.rejected}</dd></div>
    </dl></details>}
  </section>;
}
