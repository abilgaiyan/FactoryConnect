import { metricEvidenceNextAction, supervisorEvidenceReviewTab } from "../application/metric-evidence-next-action.ts";
import { SupervisorDemoOee } from "./SupervisorDemoOee.tsx";
import { formatReportDate, formatReportTimestamp } from "./date-formatting.ts";
import { useEffect, useMemo, useRef, useState, type FormEvent } from "react";
import type { DashboardApplicationRuntime } from "../application/application-runtime.ts";
import { isProductionDayIdentity } from "../application/production-day-shift-reporting.ts";
import { useShiftPerformanceOverview } from "../application/use-shift-performance-overview.ts";
import { formatActivityDuration, loadActivityReport, type ActivityReport } from "../application/machine-activity-report.ts";
import { ShiftPerformancePageStateView } from "./ShiftPerformancePageStateView.tsx";
import { ShiftPerformanceOverviewView, performanceText } from "./ShiftPerformanceOverviewView.tsx";
import type { ShiftPerformanceMachine, ShiftPerformanceOverview, ShiftPerformanceShift } from "./shift-performance-model.ts";
import { MachineActivityEvidence } from "./MachineActivityEvidence.tsx";
import { SupervisorLocalEntryForm } from "./SupervisorLocalEntryForm.tsx";
import { SupervisorLocalShiftTargets } from "./SupervisorLocalShiftTargets.tsx";
import { SupervisorQuantitySourceInspection } from "./SupervisorQuantitySourceInspection.tsx";
import { SupervisorAcceptedProductionReadout } from "./SupervisorAcceptedProductionReadout.tsx";
import { SupervisorTargetAchievement } from "./SupervisorTargetAchievement.tsx";
import { SupervisorIdealCycle } from "./SupervisorIdealCycle.tsx";
import { CncShiftEvidencePreview } from "./CncShiftEvidencePreview.tsx";

export function occurrenceKey(machine: ShiftPerformanceMachine, occurrence: ShiftPerformanceShift): string {
  return JSON.stringify([machine.machineId, machine.processorId, machine.siteId, machine.productionLineId,
    occurrence.shift.shiftScheduleAssignmentId, occurrence.shift.shiftId, occurrence.shift.startsAtUtc, occurrence.shift.endsAtUtc]);
}

function exportShiftOeeCsv(overview: ShiftPerformanceOverview, machine: ShiftPerformanceMachine, occurrence: ShiftPerformanceShift) {
  exportOeeCsv(overview, [{ machine, occurrence }], "supervisor-shift-oee.csv");
}

function exportOeeCsv(overview: ShiftPerformanceOverview,
  occurrences: ReadonlyArray<{ machine: ShiftPerformanceMachine; occurrence: ShiftPerformanceShift }>, filename: string) {
  const cell = (value: string) => {
    const safe = /^\s*[=+@-]/.test(value) ? "'" + value : value;
    return '"' + safe.replace(/"/g, '""') + '"';
  };
  const columns = ["Production day", "Machine ID", "Reporting processor", "Site ID", "Shift ID", "Shift assignment", "Shift start UTC", "Shift end UTC", "Metric", "Status", "Value", "Unit", "Reason code", "Reason operand"];
  const rows = occurrences.flatMap(({ machine, occurrence }) => {
    const base = [overview.productionDay, machine.machineId, machine.processorId, machine.siteId, occurrence.shift.shiftId, occurrence.shift.shiftScheduleAssignmentId, occurrence.shift.startsAtUtc, occurrence.shift.endsAtUtc];
    return ([
      ["Availability", occurrence.availability], ["Performance", occurrence.performance],
      ["Quality", occurrence.quality], ["OEE", occurrence.oee],
    ] as const).map(([name, metric]) => [...base, name, metric.state,
      metric.state === "calculated" ? String(metric.value) : "",
      metric.state === "calculated" ? metric.unit : "",
      metric.state === "unavailable" || metric.state === "insufficient-evidence" ? metric.reasonCode ?? "" : "",
      metric.state === "unavailable" || metric.state === "insufficient-evidence" ? metric.reasonOperandName ?? "" : "",
    ]);
  });
  const csv = [columns, ...rows].map(row => row.map(cell).join(",")).join("\r\n");
  const href = URL.createObjectURL(new Blob(["\uFEFF", csv], { type: "text/csv;charset=utf-8" }));
  const anchor = document.createElement("a");
  anchor.href = href;
  anchor.download = filename;
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  URL.revokeObjectURL(href);
}

export function SupervisorReadOnly({ runtime }: { readonly runtime: DashboardApplicationRuntime }) {
  const [sourceIndex, setSourceIndex] = useState("");
  const [day, setDay] = useState("");
  const [error, setError] = useState("");
  const [request, setRequest] = useState<{ sourceIndex: number; day: string; generation: number } | null>(null);
  const [generation, setGeneration] = useState(0);
  function submit(event: FormEvent) {
    event.preventDefault(); setRequest(null);
    if (sourceIndex === "" || !runtime.configuration.sources[Number(sourceIndex)] || !isProductionDayIdentity(day)) {
      setError("Select one configured machine / processor and a valid production business date."); return;
    }
    setError(""); setGeneration(value => value + 1);
    setRequest({ sourceIndex: Number(sourceIndex), day, generation: generation + 1 });
  }
  return <>
    <form onSubmit={submit} className="supervisor-controls">
      <label>Machine / reporting processor<select value={sourceIndex} onChange={event => { setSourceIndex(event.target.value); setRequest(null); setError(""); }}>
        <option value="">Select a configured source</option>
        {runtime.configuration.sources.map((source, index) => <option key={index} value={index}>{source.displayName}{runtime.configuration.sources.filter(item => item.displayName === source.displayName).length > 1 ? ` · Source ${index + 1}` : ""}</option>)}
      </select></label>
      <label>Production business date<input type="date" value={day} onChange={event => { setDay(event.target.value); setRequest(null); setError(""); }} /></label>
      <button type="submit">Load shift occurrences</button>
    </form>
    {!runtime.configuration.sources.length && <p>No configured reporting sources. No sample machines have been substituted.</p>}
    {error && <p role="alert">{error}</p>}
    {request && <ShiftRead key={`${request.sourceIndex}:${request.day}:${request.generation}`} runtime={runtime} sourceIndex={request.sourceIndex} day={request.day} />}
  </>;
}

function ShiftRead({ runtime, sourceIndex, day }: { readonly runtime: DashboardApplicationRuntime; readonly sourceIndex: number; readonly day: string }) {
  const scopedRuntime = useMemo(() => ({ ...runtime, configuration: { ...runtime.configuration, sources: [runtime.configuration.sources[sourceIndex]!] } }), [runtime, sourceIndex]);
  const { state } = useShiftPerformanceOverview(day, scopedRuntime);
  return state.kind === "success" && !state.isRefreshing
    ? <OccurrenceRead key={day} overview={state.overview} runtime={scopedRuntime} />
    : <ShiftPerformancePageStateView state={state} />;
}

function OccurrenceRead({ overview, runtime }: { readonly overview: ShiftPerformanceOverview; readonly runtime: DashboardApplicationRuntime }) {
  const [selectedKey, setSelectedKey] = useState("");
  const [activeView, setActiveView] = useState<"overview" | "production" | "cycle" | "targets" | "activity" | "reviews" | "completion" | "diagnostics">("overview");
  const [reviewView, setReviewView] = useState<"production" | "cycle" | "targets">("production");
  const [cycleVisited, setCycleVisited] = useState(false);
  useEffect(() => { if (activeView === "cycle" || (activeView === "reviews" && reviewView === "cycle")) setCycleVisited(true); }, [activeView, reviewView]);
  const occurrences = overview.groups.flatMap(group => group.machines.flatMap(machine => machine.shifts.map(occurrence => ({ machine, occurrence }))));
  const selected = occurrences.find(({ machine, occurrence }) => occurrenceKey(machine, occurrence) === selectedKey);
  const [editStatus, setEditStatus] = useState<{key: string; view: string; completed: boolean} | null>(null);
  const editView = activeView === "production" || activeView === "cycle" || activeView === "targets" || activeView === "reviews";
  useEffect(() => {
    setEditStatus(null);
    if (!selected || !editView) return;
    const controller = new AbortController();
    const shift = selected.occurrence.shift;
    const machineId = selected.machine.machineId;
    const query = new URLSearchParams({assignmentId: shift.shiftScheduleAssignmentId, shiftId: shift.shiftId, shiftStartsAtUtc: shift.startsAtUtc, shiftEndsAtUtc: shift.endsAtUtc});
    void fetch(`/api/supervisor/v1/machines/${encodeURIComponent(machineId)}/shift-completion?${query}`, {signal:controller.signal,cache:"no-store",redirect:"error"})
      .then(async response => {
        if (!response.ok) throw new Error("Completion status unavailable");
        const body = await response.json();
        if (body.machineId?.toLowerCase() !== machineId.toLowerCase() || body.assignmentId !== shift.shiftScheduleAssignmentId ||
            body.shiftId !== shift.shiftId || Date.parse(body.shiftStartsAtUtc) !== Date.parse(shift.startsAtUtc) ||
            Date.parse(body.shiftEndsAtUtc) !== Date.parse(shift.endsAtUtc) ||
            !(body.current === null || typeof body.current?.isCompleted === "boolean")) throw new Error("Invalid completion status");
        if (!controller.signal.aborted) setEditStatus({key:selectedKey,view:activeView,completed:body.current?.isCompleted === true});
      }).catch(() => {});
    return () => controller.abort();
  }, [selectedKey, activeView, reviewView, editView, selected?.machine.machineId, selected?.occurrence.shift.shiftScheduleAssignmentId, selected?.occurrence.shift.shiftId, selected?.occurrence.shift.startsAtUtc, selected?.occurrence.shift.endsAtUtc]);
  const targetEditable = editStatus?.key === selectedKey && editStatus.view === activeView && !editStatus.completed;
  const oeeBlockers = new Map<string, { count: number; firstOccurrenceKey: string }>();
  for (const { machine, occurrence } of occurrences) {
    if (occurrence.oee.state === "calculated") continue;
    const reasons = [occurrence.performance, occurrence.quality, occurrence.availability]
      .flatMap(metric => metric.state === "insufficient-evidence" || metric.state === "unavailable"
        ? [metric.reasonCode?.trim()].filter((reason): reason is string => Boolean(reason)) : []);
    const distinct = new Set(reasons.length ? reasons : [occurrence.oee.state === "missing" ? "OEE not returned" : occurrence.oee.reasonCode?.trim() || "Reason not provided"]);
    for (const reason of distinct) {
      const current = oeeBlockers.get(reason);
      oeeBlockers.set(reason, { count: (current?.count ?? 0) + 1, firstOccurrenceKey: current?.firstOccurrenceKey ?? occurrenceKey(machine, occurrence) });
    }
  }
  return <>
    <div style={{display:"flex",flexWrap:"wrap",alignItems:"end",gap:"12px",marginTop:"12px"}}><label style={{flex:"1 1 320px",maxWidth:"620px"}}>Exact shift occurrence<select value={selectedKey} onChange={event => { setSelectedKey(event.target.value); setActiveView("overview"); setReviewView("production"); }}>
      <option value="">Select an exact occurrence</option>
      {occurrences.map(({ machine, occurrence }) => <option key={occurrenceKey(machine, occurrence)} value={occurrenceKey(machine, occurrence)}>
        {occurrence.shift.shiftId} · {formatReportTimestamp(occurrence.shift.startsAtUtc)} – {formatReportTimestamp(occurrence.shift.endsAtUtc)}
      </option>)}
    </select></label></div>
    <p role="status">{occurrences.length} recorded shift occurrence(s) returned for {overview.productionDay}.{!selected && " Select one to inspect its metrics and activity."}</p>
    {occurrences.length > 0 && <details><summary>Production-day reporting and evidence</summary><button type="button" onClick={() => exportOeeCsv(overview, occurrences, "supervisor-production-day-oee.csv")}>Export production-day OEE evidence (CSV)</button>
    <p>The production-day export includes all returned machine/shift occurrences, their metric statuses and evidence reasons. Missing values are blank, never zero.</p>
    <section aria-label="Shift OEE evidence coverage" className="supervisor-detail">
      <h2>OEE readiness for this production day</h2>
      <p><strong>{occurrences.filter(({ occurrence }) => occurrence.oee.state === "calculated").length}</strong> of <strong>{occurrences.length}</strong> shift occurrences have a reported calculated OEE.</p>
      <p>{occurrences.filter(({ occurrence }) => occurrence.oee.state === "insufficient-evidence").length} insufficient evidence · {occurrences.filter(({ occurrence }) => occurrence.oee.state === "unavailable").length} unavailable · {occurrences.filter(({ occurrence }) => occurrence.oee.state === "missing").length} not returned.</p>
      {oeeBlockers.size > 0 && <div aria-label="OEE evidence blockers">
        <h3>Evidence gaps to resolve</h3>
        <ul>{[...oeeBlockers.entries()].sort((a, b) => b[1].count - a[1].count || a[0].localeCompare(b[0])).map(([reason, blocker]) =>
          <li key={reason}><button type="button" onClick={() => { setSelectedKey(blocker.firstOccurrenceKey); setActiveView("overview"); }}>
            {reason}: {blocker.count} shift occurrence(s) · Inspect example
          </button></li>)}</ul>
        <p>Select a reason to inspect one affected shift. A shift may have more than one evidence gap. These are reporting reason codes, not inferred production quantities.</p>
      </div>}
      <p>Counts are per exact shift, not an average or a production total. Select a shift to inspect its evidence and reasons.</p>
    </section>
    <div className="supervisor-shift-choices" aria-label="Available shift occurrences">
      {occurrences.map(({ machine, occurrence }) => {
        const key = occurrenceKey(machine, occurrence);
        return <button type="button" key={key} aria-pressed={selectedKey === key} onClick={() => { setSelectedKey(key); setActiveView("overview"); }}>
          {occurrence.shift.shiftId} · {formatReportTimestamp(occurrence.shift.startsAtUtc)}
          {" · OEE: "}{occurrence.oee.state === "calculated" ? "Calculated" : occurrence.oee.state === "insufficient-evidence" ? "Insufficient evidence" : occurrence.oee.state === "unavailable" ? "Unavailable" : "Missing"}
        </button>;
      })}
    </div></details>}
    {!occurrences.length && <p>No authoritative shift occurrences returned. This does not establish zero production.</p>}
    {selected && <section className="supervisor-selected-shift" aria-label="Selected shift workspace">
      <p className="supervisor-shift-summary">Production business date <strong>{formatReportDate(overview.productionDay)}</strong> · Shift <strong>{selected.occurrence.shift.shiftId}</strong> · {formatReportTimestamp(selected.occurrence.shift.startsAtUtc)} – {formatReportTimestamp(selected.occurrence.shift.endsAtUtc)}</p>
      <nav className="supervisor-workspace-tabs" aria-label="Selected shift sections">
        <button type="button" aria-pressed={activeView === "overview"} onClick={() => setActiveView("overview")}>OEE overview</button>
        <button type="button" aria-pressed={activeView === "production"} onClick={() => setActiveView("production")}>Production entry</button>
        <button type="button" aria-pressed={activeView === "cycle"} onClick={() => setActiveView("cycle")}>Ideal cycle time</button>
        <button type="button" aria-pressed={activeView === "targets"} onClick={() => setActiveView("targets")}>Shift targets</button>
        <button type="button" aria-pressed={activeView === "activity"} onClick={() => setActiveView("activity")}>Machine activity</button>
        <button type="button" aria-pressed={activeView === "reviews"} onClick={() => setActiveView("reviews")}>Reviews &amp; Corrections</button>
        <button type="button" aria-pressed={activeView === "completion"} onClick={() => setActiveView("completion")}>Shift completion</button>
        <button type="button" aria-pressed={activeView === "diagnostics"} onClick={() => setActiveView("diagnostics")}>Technical details</button>
      </nav>
      <div hidden={activeView !== "overview"}>
        <h2>Shift performance</h2>
        <div style={{display:"grid",gridTemplateColumns:"repeat(auto-fit, minmax(130px, 1fr))",gap:"12px",marginBottom:"16px"}}>{([["Availability", selected.occurrence.availability], ["Performance", selected.occurrence.performance], ["Quality", selected.occurrence.quality], ["OEE", selected.occurrence.oee]] as const).map(([name, metric]) => { const display = performanceText(metric, selected.occurrence); const ratio = metric.state === "calculated" && metric.unit.toLowerCase() === "ratio" && !display.conflict; return <section key={name} className="supervisor-detail" style={{minWidth:0,overflowWrap:"anywhere"}}><h3>{name}</h3><strong style={{fontSize:"1.6rem"}}>{ratio && Number.isFinite(Number(metric.value)) ? `${(Number(metric.value)*100).toFixed(2)}%` : display.primary}</strong><p>{display.conflict ? display.evidence : metric.state === "calculated" ? "Reported" : display.evidence ?? "Not returned"}</p></section>; })}</div>

        <SupervisorDemoOee key={`demo:${selectedKey}`} machine={selected.machine} occurrence={selected.occurrence} />
        <details><summary>Detailed shift reporting and evidence</summary>
        <h2>Shift OEE performance</h2>
        <button type="button" onClick={() => exportShiftOeeCsv(overview, selected.machine, selected.occurrence)}>Export exact-shift OEE evidence (CSV)</button>
        <p>The export contains reported values, statuses and reasons only. Missing metrics remain blank, not zero.</p>
        <ShiftPerformanceOverviewView key={`metrics:${selectedKey}`} showFilters={false} overview={{ productionDay: overview.productionDay, groups: [{ groupName: null, machines: [{ ...selected.machine, shifts: [selected.occurrence] }] }] }} />
        <p>Only qualified metrics are numeric. Missing production quantities, reference time, or quality evidence remain explicitly unavailable.</p>
        <section aria-label="OEE evidence checklist">
          <h3>OEE evidence checklist</h3>
          <p>These are the reporting service's current evidence states for this exact shift, not a request to enter estimated production.</p>
          <ul>
            {([["Availability", selected.occurrence.availability], ["Performance", selected.occurrence.performance], ["Quality", selected.occurrence.quality], ["OEE", selected.occurrence.oee]] as const).map(([name, metric]) => (
              <li key={name}><strong>{name}:</strong> {metric.state === "calculated" ? "Qualified numeric result" : metric.state === "missing" ? "Not returned by reporting" : metric.state === "insufficient-evidence" ? "Insufficient evidence" : "Unavailable"}
                {metric.state !== "calculated" && metric.state !== "missing" && metric.reasonCode && <> — {metric.reasonCode}{metric.reasonOperandName ? ` (${metric.reasonOperandName})` : ""}</>}
                {(metric.state === "unavailable" || metric.state === "insufficient-evidence") &&
                  <p>Next action: {metricEvidenceNextAction(metric.reasonCode, metric.reasonOperandName)} {(() => {
                    const tab = supervisorEvidenceReviewTab(metric.reasonCode, metric.reasonOperandName);
                    return tab === null ? null : <button type="button" onClick={() => setActiveView(tab)}>
                      {tab === "production" ? "Review production entries" : tab === "cycle" ? "Review ideal cycle evidence" : "Review machine activity evidence"}
                    </button>;
                  })()}</p>}
              </li>
            ))}
          </ul>
          <details>
            <summary>How OEE is calculated and what evidence is required</summary>
            <dl>
              <dt>Availability</dt><dd>Actual production time ÷ planned operating time. Requires qualified activity and planned-time evidence.</dd>
              <dt>Performance</dt><dd>Ideal production duration ÷ actual production time. Requires qualified production quantity and applicable production reference time.</dd>
              <dt>Quality</dt><dd>Good quantity ÷ total quantity. Requires qualified good and total counts with a consistent production population.</dd>
              <dt>OEE</dt><dd>Availability × Performance × Quality. The report must establish all three components before numeric OEE is shown.</dd>
            </dl>
            <p>These are formula explanations, not recomputed values. Missing evidence is not zero, and a calculated status alone does not establish complete historical coverage.</p>
          </details>
          <p>Production entry is a local commissioning workflow. Saved or locally approved declarations do not automatically become accepted CNC quantities or qualify OEE. Resolve missing reference-time, production quantity and quality evidence through the separate qualification process.</p>
        </section></details>
      </div>
      {activeView === "completion" && <section className="supervisor-detail" aria-label="Shift completion readiness">
        <h2>Shift completion readiness</h2>
        <CompletionEvidence key={selectedKey} machine={selected.machine} occurrence={selected.occurrence} />
        <p>Readiness checklist. Completion actions revalidate evidence on the server. Reporting status does not establish completion eligibility.</p>
        <table aria-label="Reported metric readiness"><thead><tr><th>Metric</th><th>Reporting status</th></tr></thead><tbody>{([["Availability", selected.occurrence.availability], ["Performance", selected.occurrence.performance], ["Quality", selected.occurrence.quality], ["OEE", selected.occurrence.oee]] as const).map(([name, metric]) => <tr key={name}><td>{name}</td><td>{metric.state === "calculated" ? "Reported calculated" : metric.state === "missing" ? "Not returned" : metric.state === "insufficient-evidence" ? "Insufficient evidence" : "Unavailable"}</td></tr>)}</tbody></table>
        <h3>Supervisor checks</h3><p>Inspect the corresponding records for review details, cycle review status and target readiness.</p>
        <div style={{display:"flex",flexWrap:"wrap",gap:"8px"}}><button type="button" onClick={() => setActiveView("production")}>Inspect production entries</button><button type="button" onClick={() => setActiveView("cycle")}>Inspect ideal cycles</button><button type="button" onClick={() => setActiveView("targets")}>Inspect shift targets</button><button type="button" onClick={() => { setReviewView("production"); setActiveView("reviews"); }}>Inspect pending reviews</button><button type="button" onClick={() => setActiveView("activity")}>Inspect machine activity</button></div>
      </section>}
      {activeView === "reviews" && <nav className="supervisor-workspace-tabs" aria-label="Review categories">
        <button type="button" aria-pressed={reviewView === "production"} onClick={() => setReviewView("production")}>Production reviews</button>
        <button type="button" aria-pressed={reviewView === "cycle"} onClick={() => setReviewView("cycle")}>Ideal cycle reviews</button>
        <button type="button" aria-pressed={reviewView === "targets"} onClick={() => setReviewView("targets")}>Shift target history</button>
      </nav>}
      {activeView === "reviews" && reviewView === "targets" && <section className="supervisor-detail"><p>Saved targets are planning revisions. No independent target approval workflow is implemented. Review the current goal and revision history in Shift targets.</p><SupervisorLocalShiftTargets historyOnly key={`review-target:${selectedKey}`} scope={{ machineId: selected.machine.machineId, shiftScheduleAssignmentId: selected.occurrence.shift.shiftScheduleAssignmentId, shiftId: selected.occurrence.shift.shiftId, startsAtUtc: selected.occurrence.shift.startsAtUtc, endsAtUtc: selected.occurrence.shift.endsAtUtc }} /><button type="button" onClick={() => setActiveView("targets")}>Open shift targets</button></section>}
      <div hidden={activeView !== "production" && !(activeView === "reviews" && reviewView === "production")}><SupervisorLocalEntryForm key={`entries:${selectedKey}`} workspaceView={activeView === "production" ? "production" : activeView === "reviews" && reviewView === "production" ? "reviews" : "hidden"} onOpenReviews={() => { setReviewView("production"); setActiveView("reviews"); }} scope={{ machineId: selected.machine.machineId,
        shiftScheduleAssignmentId: selected.occurrence.shift.shiftScheduleAssignmentId,
        shiftId: selected.occurrence.shift.shiftId,
        startsAtUtc: selected.occurrence.shift.startsAtUtc,
        endsAtUtc: selected.occurrence.shift.endsAtUtc }} /></div>
      <div hidden={activeView !== "cycle" && !(activeView === "reviews" && reviewView === "cycle")}>{(activeView === "cycle" || (activeView === "reviews" && reviewView === "cycle") || cycleVisited) && <SupervisorIdealCycle key={`cycle:${selectedKey}`} workspaceView={activeView === "cycle" ? "cycle" : activeView === "reviews" && reviewView === "cycle" ? "reviews" : "hidden"} scope={{
        machineId: selected.machine.machineId,
        shiftScheduleAssignmentId: selected.occurrence.shift.shiftScheduleAssignmentId,
        shiftId: selected.occurrence.shift.shiftId,
        startsAtUtc: selected.occurrence.shift.startsAtUtc,
        endsAtUtc: selected.occurrence.shift.endsAtUtc
      }} />}</div>
      {activeView === "diagnostics" && <CncShiftEvidencePreview key={`cnc:${selectedKey}`} scope={{
        machineId: selected.machine.machineId,
        shiftScheduleAssignmentId: selected.occurrence.shift.shiftScheduleAssignmentId,
        shiftId: selected.occurrence.shift.shiftId,
        startsAtUtc: selected.occurrence.shift.startsAtUtc,
        endsAtUtc: selected.occurrence.shift.endsAtUtc
      }} />}
      {activeView === "targets" && <div>{!targetEditable && <p role="status">{editStatus?.key === selectedKey && editStatus.view === activeView && editStatus.completed ? "This shift is completed. Reopen the shift before making changes." : "Completion status not verified. Target editing is unavailable."}</p>}<SupervisorLocalShiftTargets key={`targets:${selectedKey}`} historyOnly={!targetEditable} scope={{
        machineId: selected.machine.machineId,
        shiftScheduleAssignmentId: selected.occurrence.shift.shiftScheduleAssignmentId,
        shiftId: selected.occurrence.shift.shiftId,
        startsAtUtc: selected.occurrence.shift.startsAtUtc,
        endsAtUtc: selected.occurrence.shift.endsAtUtc
      }} /></div>}
      <div hidden={activeView !== "activity"}><ExactActivity key={`activity:${selectedKey}`} machine={selected.machine} occurrence={selected.occurrence} timeoutMilliseconds={runtime.configuration.requestTimeoutMilliseconds} /></div>

      <div hidden={activeView !== "diagnostics"}>        <section aria-label="Shift target navigation" className="supervisor-detail">
          <h2>Production plan and actual evidence</h2>
          <SupervisorLocalShiftTargets key={`overview-target:${selectedKey}`} summaryOnly scope={{
            machineId: selected.machine.machineId,
            shiftScheduleAssignmentId: selected.occurrence.shift.shiftScheduleAssignmentId,
            shiftId: selected.occurrence.shift.shiftId,
            startsAtUtc: selected.occurrence.shift.startsAtUtc,
            endsAtUtc: selected.occurrence.shift.endsAtUtc
          }} />
          <p>SQL planning target, accepted actual, and qualified target achievement are shown separately. Target achievement is not OEE Performance.</p>
          <section aria-label="Actual production evidence readiness">
            <h3>Actual production evidence readiness</h3>
            <dl>
              <dt>Performance evidence</dt>
              <dd>{selected.occurrence.performance.state === "calculated" ? "Reporting calculated Performance; quantity completeness must still be verified separately" :
                selected.occurrence.performance.state === "missing" ? "No Performance metric returned" :
                selected.occurrence.performance.state === "insufficient-evidence" ? "Insufficient evidence" : "Unavailable"}
                {selected.occurrence.performance.state !== "calculated" && selected.occurrence.performance.state !== "missing" &&
                  selected.occurrence.performance.reasonCode ? ` — ${selected.occurrence.performance.reasonCode}` : ""}</dd>
              <dt>Quality evidence</dt>
              <dd>{selected.occurrence.quality.state === "calculated" ? "Reporting calculated Quality; good/rejected quantity coverage must still be verified separately" :
                selected.occurrence.quality.state === "missing" ? "No Quality metric returned" :
                selected.occurrence.quality.state === "insufficient-evidence" ? "Insufficient evidence" : "Unavailable"}
                {selected.occurrence.quality.state !== "calculated" && selected.occurrence.quality.state !== "missing" &&
                  selected.occurrence.quality.reasonCode ? ` — ${selected.occurrence.quality.reasonCode}` : ""}</dd>
              <dt>Verified produced quantity</dt><dd>Not supplied by this reporting response; no actual quantity or attainment percentage calculated</dd>
            </dl>
          </section>
          <SupervisorAcceptedProductionReadout key={`accepted:${selectedKey}`} machine={selected.machine} shift={selected.occurrence} />
          <SupervisorTargetAchievement key={`achievement:${selectedKey}`} machine={selected.machine} shift={selected.occurrence} />
          {activeView === "diagnostics" && <SupervisorQuantitySourceInspection key={`quantity:${selectedKey}`} machine={selected.machine} shift={selected.occurrence} />}
          <button type="button" onClick={() => setActiveView("targets")}>View current shift target</button>
          <button type="button" onClick={() => setActiveView("production")}>View supervisor production entries</button>
        </section>
<section aria-label="Reporting evidence provenance">
        <h2>Reporting evidence provenance</h2>
        <p>Site {selected.machine.siteId} · Line {selected.machine.productionLineId}</p>
        <p>Assignment {selected.occurrence.shift.shiftScheduleAssignmentId}</p>
        <dl>
          <dt>Machine ID</dt><dd><code>{selected.machine.machineId}</code></dd>
          <dt>Reporting processor</dt><dd><code>{selected.machine.processorId}</code></dd>
          <dt>Shift assignment</dt><dd><code>{selected.occurrence.shift.shiftScheduleAssignmentId}</code></dd>
          <dt>Reporting source revision</dt><dd><code>{selected.occurrence.sourceRevision === null ? "Not returned" : JSON.stringify(selected.occurrence.sourceRevision)}</code></dd>
        </dl>
        <p>Metric evidence read time is not provided. Metrics and activity use independent reads and revision domains; no common atomic snapshot is claimed.</p>
      </section></div>
    </section>}
  </>;
}

function CompletionEvidence({ machine, occurrence }: { readonly machine: ShiftPerformanceMachine; readonly occurrence: ShiftPerformanceShift }) {
  const [result, setResult] = useState<{scheduledShiftEnded: boolean; approvedSingleDeclaration: boolean; effectiveIdealCycleSeconds: number | null; cycleSource: string | null; currentCycleCount: number; unreviewedCurrentCycleCount: number; currentTarget: {targetRevisionId: string; revisionNumber: number; targetQuantity: number; quantityUnit: string} | null; productionReviews: {declarationCount: number; pendingCurrentReviews: number; rejectedCurrentReviews: number; approvedCurrentReviews: number}} | null>(null);
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);
  const shift = occurrence.shift;
  useEffect(() => {
    const controller = new AbortController();
    setResult(null); setError("");
    const query = new URLSearchParams({assignmentId: shift.shiftScheduleAssignmentId, shiftId: shift.shiftId, shiftStartsAtUtc: shift.startsAtUtc, shiftEndsAtUtc: shift.endsAtUtc});
    void fetch(`/api/supervisor/v1/machines/${encodeURIComponent(machine.machineId)}/shift-completion-readiness?${query}`, {signal: controller.signal, cache: "no-store", redirect: "error"})
      .then(async response => {
        if (!response.ok) throw new Error("Readiness unavailable (HTTP " + response.status + ")");
        const body = await response.json();
        const target = body?.currentTarget;
        if (!body || !Number.isSafeInteger(body.currentCycleCount) || body.currentCycleCount < 0 ||
          !Number.isSafeInteger(body.unreviewedCurrentCycleCount) || body.unreviewedCurrentCycleCount < 0 || body.unreviewedCurrentCycleCount > body.currentCycleCount ||
          !(target === null || (target && typeof target.targetRevisionId === "string" && Number.isSafeInteger(target.revisionNumber) && target.revisionNumber > 0 &&
            typeof target.targetQuantity === "number" && Number.isFinite(target.targetQuantity) && target.targetQuantity >= 0 && typeof target.quantityUnit === "string")))
          throw new Error("Invalid cycle or target readiness");
        const reviews = body?.productionReviews;
        if (!reviews || ![reviews.declarationCount, reviews.pendingCurrentReviews, reviews.rejectedCurrentReviews, reviews.approvedCurrentReviews].every(n => Number.isSafeInteger(n) && n >= 0) ||
          reviews.declarationCount !== reviews.pendingCurrentReviews + reviews.rejectedCurrentReviews + reviews.approvedCurrentReviews)
          throw new Error("Invalid production review counts");
        if (!body || body.machineId?.toLowerCase() !== machine.machineId.toLowerCase() || body.assignmentId !== shift.shiftScheduleAssignmentId || body.shiftId !== shift.shiftId ||
          Date.parse(body.shiftStartsAtUtc) !== Date.parse(shift.startsAtUtc) || Date.parse(body.shiftEndsAtUtc) !== Date.parse(shift.endsAtUtc) ||
          typeof body.scheduledShiftEnded !== "boolean" || typeof body.approvedSingleDeclaration !== "boolean" ||
          !(body.effectiveIdealCycleSeconds === null || (typeof body.effectiveIdealCycleSeconds === "number" && Number.isFinite(body.effectiveIdealCycleSeconds) && body.effectiveIdealCycleSeconds > 0)) ||
          !(body.cycleSource === null || typeof body.cycleSource === "string") || body.completionEligibilityEstablished !== false)
          throw new Error("Invalid readiness response");
        if (!controller.signal.aborted) setResult(body);
      }).catch(() => { if (!controller.signal.aborted) setError("Server readiness unavailable; no completion eligibility established."); });
    return () => controller.abort();
  }, [machine.machineId, shift.shiftScheduleAssignmentId, shift.shiftId, shift.startsAtUtc, shift.endsAtUtc, attempt]);
  return <section aria-label="Server readiness evidence">
    <button type="button" onClick={() => setAttempt(n => n + 1)}>Refresh readiness</button>
    {error ? <p role="alert">{error}</p> : result ? <dl style={{display:"grid",gridTemplateColumns:"repeat(auto-fit, minmax(210px, 1fr))",gap:"12px"}}>
      <div style={{border:"1px solid #d9e2ec",borderRadius:"6px",padding:"12px",minWidth:0}}><dt>Scheduled shift end</dt><dd style={{margin:0,overflowWrap:"anywhere"}}>{result.scheduledShiftEnded ? "Ended (server clock)" : "Not ended"}</dd></div>
      <div style={{border:"1px solid #d9e2ec",borderRadius:"6px",padding:"12px",minWidth:0}}><dt>Production declarations</dt><dd style={{margin:0,overflowWrap:"anywhere"}}>{result.productionReviews.declarationCount}</dd></div>
      <div style={{border:"1px solid #d9e2ec",borderRadius:"6px",padding:"12px",minWidth:0}}><dt>Approved current reviews</dt><dd style={{margin:0,overflowWrap:"anywhere"}}>{result.productionReviews.approvedCurrentReviews}</dd></div>
      <div style={{border:"1px solid #d9e2ec",borderRadius:"6px",padding:"12px",minWidth:0}}><dt>Pending current reviews</dt><dd style={{margin:0,overflowWrap:"anywhere"}}>{result.productionReviews.pendingCurrentReviews}</dd></div>
      <div style={{border:"1px solid #d9e2ec",borderRadius:"6px",padding:"12px",minWidth:0}}><dt>Rejected current reviews</dt><dd style={{margin:0,overflowWrap:"anywhere"}}>{result.productionReviews.rejectedCurrentReviews}</dd></div>
      <div style={{border:"1px solid #d9e2ec",borderRadius:"6px",padding:"12px",minWidth:0}}><dt>Single approved current declaration</dt><dd style={{margin:0,overflowWrap:"anywhere"}}>{result.approvedSingleDeclaration ? "Verified for demonstration" : "Not established"}</dd></div>
      <div style={{border:"1px solid #d9e2ec",borderRadius:"6px",padding:"12px",minWidth:0}}><dt>Effective ideal cycle</dt><dd style={{margin:0,overflowWrap:"anywhere"}}>{result.effectiveIdealCycleSeconds === null ? "Unavailable" : result.effectiveIdealCycleSeconds + " seconds/piece"}{result.cycleSource ? " · " + result.cycleSource : ""}</dd></div>
      <div style={{border:"1px solid #d9e2ec",borderRadius:"6px",padding:"12px",minWidth:0}}><dt>Current ideal cycle contexts</dt><dd style={{margin:0,overflowWrap:"anywhere"}}>{result.currentCycleCount}</dd></div>
      <div style={{border:"1px solid #d9e2ec",borderRadius:"6px",padding:"12px",minWidth:0}}><dt>Current cycle revisions without explicit review</dt><dd style={{margin:0,overflowWrap:"anywhere"}}>{result.unreviewedCurrentCycleCount} (not necessarily blockers; a sole applicable initial cycle may be automatic)</dd></div>
      <div style={{border:"1px solid #d9e2ec",borderRadius:"6px",padding:"12px",minWidth:0}}><dt>Current shift target</dt><dd style={{margin:0,overflowWrap:"anywhere"}}>{result.currentTarget ? result.currentTarget.targetQuantity + " " + result.currentTarget.quantityUnit + " · Revision " + result.currentTarget.revisionNumber : "Not set"}</dd></div>
    </dl> : <p role="status">Checking server readiness…</p>}
    <CompletionHistory key={JSON.stringify([machine.machineId, shift.shiftScheduleAssignmentId, shift.shiftId, shift.startsAtUtc, shift.endsAtUtc])} machine={machine} occurrence={occurrence} ready={!!result && !error && result.scheduledShiftEnded && result.approvedSingleDeclaration && result.effectiveIdealCycleSeconds !== null && result.productionReviews.declarationCount === 1 && result.productionReviews.approvedCurrentReviews === 1} />
    <p>Counts refer to current revisions. Unreviewed cycle contexts may be unrelated to production or automatically applicable. Targets are planning data, not OEE evidence. Reads are not a common atomic snapshot; completion eligibility is not established.</p>
  </section>;
}

type CompletionHistoryItem = {completionRevisionId: string; revisionNumber: number; isCompleted: boolean; recordedBy: string; recordedAtUtc: string; reason: string | null};
type CompletionHistoryPage = {current: CompletionHistoryItem | null; items: CompletionHistoryItem[]; hasMore: boolean};

// Preserve uncertain writes across tab navigation within this browser runtime.
const unresolvedCompletionRequests = new Map<string, string>();
const activeCompletionRequests = new Set<string>();

function CompletionHistory({machine, occurrence, ready}: {machine: ShiftPerformanceMachine; occurrence: ShiftPerformanceShift; ready: boolean}) {
  const shift = occurrence.shift;
  const [page, setPage] = useState<CompletionHistoryPage | null>(null);
  const [cursors, setCursors] = useState<(number | null)[]>([null]);
  const [attempt, setAttempt] = useState(0);
  const [error, setError] = useState("");
  const [reason, setReason] = useState("");
  const [saving, setSaving] = useState(false);
  const [writeError, setWriteError] = useState("");
  const scopeKey = JSON.stringify([machine.machineId, shift.shiftScheduleAssignmentId, shift.shiftId, shift.startsAtUtc, shift.endsAtUtc]);
  const [pending, setPending] = useState<string | null>(() => unresolvedCompletionRequests.get(scopeKey) ?? null);
  const inFlight = useRef(false);
  async function submit() {
    if (inFlight.current || activeCompletionRequests.has(scopeKey) || !page || (!pending && (page.current?.isCompleted ? !reason.trim() : !ready))) return;
    if (pending && !unresolvedCompletionRequests.has(scopeKey)) {
      unresolvedCompletionRequests.delete(scopeKey); setPending(null); setPage(null); setCursors([null]); setAttempt(n => n + 1); return;
    }
    const body = unresolvedCompletionRequests.get(scopeKey) ?? pending ?? JSON.stringify({completionRevisionId: crypto.randomUUID(),
      expectedHeadRevisionId: page.current?.completionRevisionId ?? null,
      shiftScheduleAssignmentId: shift.shiftScheduleAssignmentId, shiftId: shift.shiftId,
      shiftStartsAtUtc: shift.startsAtUtc, shiftEndsAtUtc: shift.endsAtUtc,
      revisionNumber: (page.current?.revisionNumber ?? 0) + 1,
      isCompleted: !page.current?.isCompleted, reason: page.current?.isCompleted ? reason.trim() : null});
    activeCompletionRequests.add(scopeKey); unresolvedCompletionRequests.set(scopeKey, body);
    inFlight.current = true; setSaving(true); setPending(body); setWriteError("");
    try {
      const response = await fetch(`/api/supervisor/v1/machines/${encodeURIComponent(machine.machineId)}/shift-completion`, {
        method:"POST", headers:{"Content-Type":"application/json","X-FC-Request":"shift-completion"}, body, redirect:"error"});
      if (!response.ok) {
        if ([400,401,403,409,422].includes(response.status)) {
          unresolvedCompletionRequests.delete(scopeKey); setPending(null); setPage(null); setCursors([null]); setAttempt(n => n + 1);
          setWriteError("Completion request rejected (HTTP " + response.status + "). Review current evidence and status.");
          return;
        }
        throw new Error("Uncertain write outcome");
      }
      const receipt = await response.json();
      if (receipt.completionRevisionId?.toLowerCase() !== JSON.parse(body).completionRevisionId.toLowerCase() ||
          typeof receipt.alreadyExists !== "boolean") throw new Error("Invalid receipt");
      unresolvedCompletionRequests.delete(scopeKey); setPending(null); setReason(""); setPage(null); setCursors([null]); setAttempt(n => n + 1);
    } catch {
      setWriteError("Completion outcome uncertain. Retry the identical request before starting another action.");
    } finally {activeCompletionRequests.delete(scopeKey); inFlight.current = false; setSaving(false);}
  }
  const before = cursors[cursors.length - 1];
  useEffect(() => {
    const controller = new AbortController();
    setPage(null); setError("");
    const query = new URLSearchParams({assignmentId: shift.shiftScheduleAssignmentId, shiftId: shift.shiftId, shiftStartsAtUtc: shift.startsAtUtc, shiftEndsAtUtc: shift.endsAtUtc});
    if (before !== null) query.set("beforeRevision", String(before));
    void fetch(`/api/supervisor/v1/machines/${encodeURIComponent(machine.machineId)}/shift-completion?${query}`, {signal: controller.signal, cache:"no-store", redirect:"error"})
      .then(async response => {
        if (!response.ok) throw new Error("HTTP " + response.status);
        const body = await response.json();
        const valid = (item: CompletionHistoryItem) => item && typeof item.completionRevisionId === "string" &&
          Number.isSafeInteger(item.revisionNumber) && item.revisionNumber > 0 && typeof item.isCompleted === "boolean" &&
          item.isCompleted === (item.revisionNumber % 2 === 1) && typeof item.recordedBy === "string" &&
          typeof item.recordedAtUtc === "string" && Number.isFinite(Date.parse(item.recordedAtUtc)) &&
          (item.reason === null || typeof item.reason === "string");
        if (!body || body.machineId?.toLowerCase() !== machine.machineId.toLowerCase() ||
          body.assignmentId !== shift.shiftScheduleAssignmentId || body.shiftId !== shift.shiftId ||
          Date.parse(body.shiftStartsAtUtc) !== Date.parse(shift.startsAtUtc) || Date.parse(body.shiftEndsAtUtc) !== Date.parse(shift.endsAtUtc) ||
          !(body.current === null || valid(body.current)) || !Array.isArray(body.items) || body.items.length > 25 ||
          !body.items.every(valid) || typeof body.hasMore !== "boolean" || (body.hasMore && body.items.length !== 25))
          throw new Error("Invalid completion history");
        if (!controller.signal.aborted) setPage(body);
      }).catch(() => {if (!controller.signal.aborted) setError("Completion history unavailable. Current status is unknown.");});
    return () => controller.abort();
  }, [machine.machineId, shift.shiftScheduleAssignmentId, shift.shiftId, shift.startsAtUtc, shift.endsAtUtc, before, attempt]);
  return <section aria-label="Persisted shift completion">
    <h3>Shift completion status</h3>
    {writeError && <p role="alert">{writeError}</p>}
    <button type="button" disabled={saving || pending !== null} onClick={() => {setPage(null); setCursors([null]); setAttempt(n => n + 1);}}>Refresh completion status</button>
    {error ? <p role="alert">{error}</p> : !page ? <p role="status">Loading completion history…</p> : <>
      <p><strong>{page.current === null ? "Open — no completion recorded" : page.current.isCompleted ? "Completed" : "Reopened"}</strong>{page.current && " · Revision " + page.current.revisionNumber}</p>
      {page.current?.isCompleted && <label>Reopening reason <textarea maxLength={2000} value={reason} disabled={saving || pending !== null} onChange={event => setReason(event.target.value)} /></label>}
      <button type="button" disabled={saving || (!pending && (page.current?.isCompleted ? !reason.trim() : !ready))} onClick={() => void submit()}>{saving ? "Saving…" : pending ? "Retry completion request" : page.current?.isCompleted ? "Reopen shift" : "Complete shift"}</button>
      <p>Local commissioning only. Completion records operational status. Supervisor writes are subject to server-side completion guards.</p>
      <h3>Completion revision history</h3>
      <table><thead><tr><th>Revision</th><th>Status</th><th>Recorded by</th><th>Recorded UTC</th><th>Reason</th></tr></thead>
      <tbody>{page.items.map(item => <tr key={item.completionRevisionId}><td>{item.revisionNumber}</td><td>{item.isCompleted ? "Completed" : "Reopened"}</td><td>{item.recordedBy}</td><td>{item.recordedAtUtc}</td><td>{item.reason ?? "—"}</td></tr>)}</tbody></table>
      {page.items.length === 0 && <p>No completion revisions on this page.</p>}
      <button type="button" disabled={saving || pending !== null || cursors.length === 1} onClick={() => {setPage(null); setCursors(old => old.slice(0,-1));}}>Previous</button>
      <span> Page {cursors.length} </span>
      <button type="button" disabled={saving || pending !== null || !page.hasMore || page.items.length === 0} onClick={() => { const last = page.items[page.items.length - 1]; if (page.hasMore && last) {setPage(null); setCursors(old => [...old, last.revisionNumber]);} }}>Next</button>
    </>}
  </section>;
}

function ExactActivity({ machine, occurrence, timeoutMilliseconds }: { readonly machine: ShiftPerformanceMachine; readonly occurrence: ShiftPerformanceShift; readonly timeoutMilliseconds: number }) {
  const [result, setResult] = useState<ActivityReport | null>(null);
  const [error, setError] = useState("");
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let current = true;
    const controller = new AbortController();
    const timeout = setTimeout(() => controller.abort(), timeoutMilliseconds);
    setResult(null); setError("");
    void loadActivityReport(machine.machineId, { fromInclusive: occurrence.shift.startsAtUtc, toExclusive: occurrence.shift.endsAtUtc }, controller.signal).then(report => {
      if (current && !controller.signal.aborted) setResult(report);
    }, () => {
      if (current) setError(controller.signal.aborted ? "Activity request timed out; no activity evidence established." : "Activity read unavailable or invalid; no activity evidence established.");
    }).finally(() => clearTimeout(timeout));
    return () => { current = false; controller.abort(); clearTimeout(timeout); };
  }, [machine.machineId, occurrence.shift.startsAtUtc, occurrence.shift.endsAtUtc, timeoutMilliseconds, attempt]);
  return <section className="activity-report" aria-label="Exact shift activity">
    <h2>Recorded activity · read only</h2>
    <p>Closed stored periods only. Displayed bounds may be clipped to this occurrence; original source bounds remain visible. Open periods, missing coverage and recorded Unknown are different conditions.</p>
    <p>Durable explanation actions are unavailable. The API does not return the complete publication revision/output ordinal reference. Positions are inspection provenance, not a replacement exact-event key.</p>
    {error ? <><p role="alert">{error} No sample fallback.</p><button type="button" onClick={() => setAttempt(value => value + 1)}>Retry activity</button></>
      : result ? <><p>Unrepresented coverage: {formatActivityDuration(result.unrepresentedTicks)}. Not proof of downtime or acquisition failure.</p><MachineActivityEvidence report={result} /></>
      : <p role="status">Loading exact shift activity…</p>}
  </section>;
}
