import { useState } from "react";
import { ProductionReportFilters } from "./ProductionReportHeader.ts";
import { ManagementProductionReport } from "./ManagementProductionReport.tsx";
import { ProductionLineOeePanel } from "./ProductionLineOeePanel.tsx";
import { SupervisorDemoOee } from "./SupervisorDemoOee.tsx";
import { formatReportDate, formatReportTimestamp } from "./date-formatting.ts";
import type {
  PresentedMetric,
  ShiftPerformanceGroup,
  ShiftPerformanceMachine,
  ShiftPerformanceOverview,
  ShiftPerformanceShift,
} from "./shift-performance-model.ts";
import { metricEvidenceNextAction } from "../application/metric-evidence-next-action.ts";
import { formatPresentedMetric, operationalEvidenceMessage } from "./shift-performance-view-formatting.ts";

export function useShiftFilters() {
  const [lineFilter, setLineFilter] = useState("");
  const [machineFilter, setMachineFilter] = useState("");
  const [shiftFilter, setShiftFilter] = useState("");
  return { lineFilter, setLineFilter, machineFilter, setMachineFilter, shiftFilter, setShiftFilter };
}
export type ShiftFilterState = ReturnType<typeof useShiftFilters>;
const lineKey = (machine: ShiftPerformanceMachine) => JSON.stringify([machine.siteId, machine.productionLineId]);

export function ShiftPerformanceFilters({ overview, filters }: { overview: ShiftPerformanceOverview | undefined; filters: ShiftFilterState }) {
  const { lineFilter, setLineFilter, machineFilter, setMachineFilter, shiftFilter, setShiftFilter } = filters;
  const machines = overview?.groups.flatMap(group => group.machines) ?? [];
  const lines = [...new Map(machines.map(machine => [lineKey(machine), machine])).entries()];
  const lineMachines = machines.filter(machine => !lineFilter || lineKey(machine) === lineFilter);
  const shifts = [...new Set(lineMachines.flatMap(machine => machine.shifts.map(shift => shift.shift.shiftId)))];
  return (
      <ProductionReportFilters className="report-filters" role="group" label="Equipment performance filters">
        <label>Production line <select disabled={!overview} value={lineFilter} onChange={event => { setLineFilter(event.target.value); setMachineFilter(""); setShiftFilter(""); }}>
          <option value="">All production lines</option>
          {lineFilter && !lines.some(([key]) => key === lineFilter) && <option value={lineFilter}>Selected line (not available)</option>}
          {lines.map(([key, machine]) => <option key={key} value={key}>{machine.productionLineId} · {machine.siteId}</option>)}
        </select></label>
        <label>Machine <select disabled={!overview} value={machineFilter} onChange={event => setMachineFilter(event.target.value)}>
          <option value="">All machines</option>
          {machineFilter && !lineMachines.some(machine => machineKey(machine) === machineFilter) && <option value={machineFilter}>Selected machine (not available)</option>}
          {lineMachines.map(machine => <option key={machineKey(machine)} value={machineKey(machine)}>{machine.displayName} · {machine.productionLineId}</option>)}
        </select></label>
        <label>Shift <select disabled={!overview} aria-describedby={overview ? "shift-filter-scope" : undefined} value={shiftFilter} onChange={event => setShiftFilter(event.target.value)}>
          <option value="">All shifts</option>
          {shiftFilter && !shifts.includes(shiftFilter) && <option value={shiftFilter}>Selected shift (not available)</option>}
          {shifts.map(shift => <option key={shift} value={shift}>{shift}</option>)}
        </select></label>
        <button type="button" disabled={!overview} onClick={() => { setLineFilter(""); setMachineFilter(""); setShiftFilter(""); }}>Reset filters</button>
      </ProductionReportFilters>
  );
}

export function filterShiftPerformanceOverview(overview: ShiftPerformanceOverview, { lineFilter, machineFilter, shiftFilter }: Pick<ShiftFilterState, "lineFilter" | "machineFilter" | "shiftFilter">): ShiftPerformanceOverview {
  const visibleGroups = overview.groups.map(group => ({
    ...group,
    machines: group.machines.filter(machine => (!lineFilter || lineKey(machine) === lineFilter) && (!machineFilter || machineKey(machine) === machineFilter))
      .map(machine => ({ ...machine, shifts: machine.shifts.filter(shift => !shiftFilter || shift.shift.shiftId === shiftFilter) }))
      .filter(machine => !shiftFilter || machine.shifts.length > 0),
  })).filter(group => group.machines.length > 0);
  return { ...overview, groups: visibleGroups };
}

export interface ShiftPerformanceOverviewViewProps {
  readonly overview: ShiftPerformanceOverview;
  readonly showFilters?: boolean;
  readonly refreshing?: boolean;
  readonly filters?: ShiftFilterState;
}

export function ShiftPerformanceOverviewView({ overview, showFilters = true, refreshing = false, filters }: ShiftPerformanceOverviewViewProps) {
  const [activeSection, setActiveSection] = useState<"overview" | "production" | "oee" | "evidence">("overview");
  const localFilters = useShiftFilters();
  const { lineFilter, machineFilter, shiftFilter } = filters ?? localFilters;
  const machines = overview.groups.flatMap(group => group.machines);
  const lineMachines = machines.filter(machine => !lineFilter || lineKey(machine) === lineFilter);
  const visibleGroups = filterShiftPerformanceOverview(overview, { lineFilter, machineFilter, shiftFilter }).groups;
  const selected = visibleGroups.flatMap(group => group.machines.flatMap(machine => machine.shifts.map(shift => ({ machine, shift }))));
  return (
    <section className={showFilters ? "equipment-performance shift-report-management" : "equipment-performance"} aria-labelledby="shift-performance-title" data-production-report-print-ready={showFilters ? !refreshing : undefined}>
      <h2 id="shift-performance-title">{showFilters && !filters ? "Report filters" : "Shift performance"}</h2>
      {showFilters && !refreshing && <div className="production-report-print-only" hidden>
        <p className="production-report-brand">FactoryConnect</p>
        <h2>Shift Performance</h2>
        <p>Production day: {formatReportDate(overview.productionDay)}</p>
        <p>Production line: {lineFilter ? (() => {
          const line = machines.find(machine => lineKey(machine) === lineFilter);
          return line ? `${line.productionLineId} · ${line.siteId}` : "Selected line (not available)";
        })() : "All production lines"} · Machine: {machineFilter ? machines.find(machine => machineKey(machine) === machineFilter)?.displayName ?? "Selected machine (not available)" : "All machines"} · Shift: {shiftFilter || "All shifts"}</p>
        <p>Printed overview; technical evidence is optional. Independently queried production, aggregate OEE and demonstration metrics are not included.</p>
      </div>}
      {!showFilters && <p className="report-eyebrow">Equipment performance · Production day: {formatReportDate(overview.productionDay)}</p>}
      {showFilters && !filters && <ShiftPerformanceFilters overview={overview} filters={localFilters} />}
      {showFilters && <p id="shift-filter-scope" className="report-scope-note">The shift filter includes every occurrence of the selected shift. Select one machine and shift occurrence for detailed KPI cards.</p>}
      <p className="report-scope-note">Each result represents one machine and shift interval. Aggregate OEE uses separately qualified evidence.</p>
      {showFilters && <nav className="report-section-nav" aria-label="Shift report sections">
        {([ ["overview", "Overview"], ["production", "Production"], ["oee", "OEE"], ["evidence", "Evidence"] ] as const).map(([id, label]) => (
          <button key={id} type="button" aria-pressed={activeSection === id} onClick={() => setActiveSection(id)}>{label}</button>
        ))}
      </nav>}
      <div className="report-section-panel" data-report-section="production" data-production-report-print-exclude hidden={showFilters && activeSection !== "production"}>
      {showFilters && selected.length > 0 && <ManagementProductionReport key={JSON.stringify([overview.productionDay, lineFilter, machineFilter, shiftFilter, selected.map(x => [machineKey(x.machine), x.shift.shift])])} occurrences={selected} active={activeSection === "production"} refreshing={refreshing} />}
      </div>
      <div className="report-section-panel" data-report-section="oee" data-production-report-print-exclude hidden={showFilters && activeSection !== "oee"}>
      {showFilters && <ProductionLineOeePanel active={activeSection === "oee"} refreshing={refreshing}
        factorySources={machines.some(machine => machine.shifts.length > 0) ? machines.map(machine => ({ machineId: machine.machineId, processorId: machine.processorId, siteId: machine.siteId, businessDate: overview.productionDay })) : []}
        lineSources={lineMachines.some(machine => (!machineFilter || machineKey(machine) === machineFilter) && machine.shifts.length > 0) ? lineMachines.filter(machine => !machineFilter || machineKey(machine) === machineFilter)
          .map(machine => ({ machineId: machine.machineId, processorId: machine.processorId, siteId: machine.siteId, businessDate: overview.productionDay })) : []} />}
      {showFilters && selected.length === 1 && <SupervisorDemoOee key={JSON.stringify([selected[0]!.machine.machineId, selected[0]!.shift.shift, selected[0]!.shift.sourceRevision])} machine={selected[0]!.machine} occurrence={selected[0]!.shift} />}
      {showFilters && selected.length !== 1 && <p className="report-scope-note">Select one machine and shift to view detailed OEE metrics.</p>}
      </div>
      <div className="report-section-panel" data-report-section="overview" hidden={showFilters && activeSection !== "overview"}>
      {showFilters && selected.length > 0 && <div className="report-summary-cards" aria-label="Selected shift coverage">
        <div><span>Machines</span><strong>{new Set(selected.map(({ machine }) => machineKey(machine))).size}</strong></div>
        <div><span>Shift occurrences</span><strong>{selected.length}</strong></div>
        <div><span>Calculated OEE</span><strong>{selected.filter(({ shift }) => shift.oee.state === "calculated").length} / {selected.length}</strong></div>
      </div>}
      {showFilters && selected.length > 0 && <div className="shift-chart-grid">
        <section className="shift-chart-card" aria-label="Machine availability comparison">
          <h3>Machine availability comparison</h3>
          <p className="report-scope-note">Each bar represents one exact shift occurrence. Missing or invalid ratios are not plotted.</p>
          {selected.map(({ machine, shift }) => {
            const metric = shift.availability;
            const value = metric.state === "calculated" && metric.unit.toLowerCase() === "ratio" ? Number(metric.value) : NaN;
            const valid = !performanceText(metric, shift).conflict && Number.isFinite(value) && value >= 0 && value <= 1;
            return <div className="shift-chart-row" key={JSON.stringify([machineKey(machine), shift.shift])}>
              <span>{machine.displayName} · {shift.shift.shiftId}<small>{formatReportTimestamp(shift.shift.startsAtUtc)}</small></span>
              {valid ? <progress max={1} value={value} aria-label={`Availability for ${machine.displayName}, ${shift.shift.shiftId}, ${shift.shift.startsAtUtc}`} /> : <span>No qualified numeric ratio</span>}
              <strong>{valid ? formatPresentedMetric(metric).primary : "—"}</strong>
            </div>;
          })}
        </section>
        <section className="shift-chart-card" aria-label="OEE calculation coverage chart">
          <h3>OEE calculation coverage</h3>
          <p className="report-scope-note">Counts of reported states, not an aggregate OEE percentage.</p>
          {(() => {
            const categories = [
              { label: "Calculated", state: "calculated" },
              { label: "Insufficient evidence", state: "insufficient-evidence" },
              { label: "Unavailable", state: "unavailable" },
              { label: "Not returned", state: "missing" },
              { label: "Evidence conflict", state: "conflict" },
            ].map(category => ({ ...category, count: selected.filter(({ shift }) => (performanceText(shift.oee, shift).conflict ? "conflict" : shift.oee.state) === category.state).length }));
            return <>
              <div className="shift-coverage-bar" aria-hidden="true">{categories.filter(category => category.count > 0).map(category => <span key={category.state} data-coverage={category.state} style={{ flexGrow: category.count }} />)}</div>
              <ul className="shift-coverage-legend">{categories.filter(category => category.state !== "conflict" || category.count > 0).map(category => <li key={category.state}><span data-coverage={category.state} aria-hidden="true" />{category.label}<strong>{category.count}</strong></li>)}</ul>
            </>;
          })()}
        </section>
      </div>}
      {selected.length === 1 && <p className="report-scope-note">Selected: {selected[0]!.machine.displayName} · {selected[0]!.shift.shift.shiftId} · {formatReportTimestamp(selected[0]!.shift.shift.startsAtUtc)} – {formatReportTimestamp(selected[0]!.shift.shift.endsAtUtc)}</p>}
      {selected.length === 1 && <section className="performance-kpis" aria-label="Selected shift metrics">
        {[selected[0]!.shift.availability, selected[0]!.shift.utilization, selected[0]!.shift.performance, selected[0]!.shift.quality, selected[0]!.shift.oee].map(metric => {
          const text = performanceText(metric, selected[0]!.shift);
          return <article key={metric.metricKey} className="performance-kpi" data-state={text.conflict ? "conflict" : metric.state}>
            <h3>{metricLabel(metric.metricKey)}</h3><p>{text.primary}</p>{text.evidence && <small>{text.evidence}</small>}
            {!text.conflict && (metric.state === "unavailable" || metric.state === "insufficient-evidence") &&
              <p className="report-scope-note">Next action: {metricEvidenceNextAction(metric.reasonCode, metric.reasonOperandName)}</p>}
          </article>;
        })}
      </section>}

      {selected.length === 1 && <section aria-label="Selected shift OEE component chart">
        <h3>OEE component chart</h3>
        <p className="report-scope-note">Reported Availability, Performance, Quality and OEE for the exact selected shift. Missing, invalid or conflicting ratios are not plotted.</p>
        {([["Availability", selected[0]!.shift.availability], ["Performance", selected[0]!.shift.performance], ["Quality", selected[0]!.shift.quality], ["OEE", selected[0]!.shift.oee]] as const).map(([label, metric]) => {
          const invalidAvailability = selected[0]!.shift.availability.state === "calculated"
            && selected[0]!.shift.availability.unit.toLowerCase() === "ratio"
            && ratioAboveOne(String(selected[0]!.shift.availability.value));
          const value = metric.state === "calculated" && metric.unit.toLowerCase() === "ratio"
            ? Number(metric.value) : NaN;
          const valid = !(invalidAvailability && (label === "Availability" || label === "OEE"))
            && Number.isFinite(value) && value >= 0 && value <= 1;
          return <div key={label} style={{ display: "grid", gridTemplateColumns: "minmax(7rem, 1fr) minmax(8rem, 3fr) auto", gap: "0.75rem", alignItems: "center", marginBottom: "0.5rem" }}>
            <span>{label}</span>
            {valid ? <progress max={1} value={value} aria-label={label + " for selected shift"} style={{ width: "100%" }} />
              : <span>{invalidAvailability && (label === "Availability" || label === "OEE") ? "Evidence conflict" : "No qualified numeric ratio"}</span>}
            <span>{valid ? formatPresentedMetric(metric).primary : "—"}</span>
          </div>;
        })}
      </section>}
      {selected.length > 1 && <section aria-label="Shift OEE comparison">
        <h3>Shift OEE comparison</h3>
        <p className="report-scope-note">Each bar represents one machine and exact shift occurrence. Missing or conflicting OEE is not plotted.</p>
        {selected.map(({ machine, shift }) => {
          const metric = shift.oee;
          const availabilityConflict = shift.availability.state === "calculated"
            && shift.availability.unit.toLowerCase() === "ratio"
            && ratioAboveOne(String(shift.availability.value));
          const value = metric.state === "calculated" && metric.unit.toLowerCase() === "ratio"
            ? Number(metric.value) : NaN;
          const valid = !availabilityConflict && Number.isFinite(value) && value >= 0 && value <= 1;
          return <div key={JSON.stringify([machineKey(machine), shift.shift])}
            style={{ display: "grid", gridTemplateColumns: "minmax(10rem, 1fr) minmax(8rem, 3fr) auto", gap: "0.75rem", alignItems: "center", marginBottom: "0.5rem" }}>
            <span>{machine.displayName} · {shift.shift.shiftId} · {formatReportTimestamp(shift.shift.startsAtUtc)}</span>
            {valid
              ? <progress max={1} value={value} aria-label={`OEE for ${machine.displayName}, ${shift.shift.shiftId}, ${shift.shift.startsAtUtc}`} style={{ width: "100%" }} />
              : <span>No qualified numeric OEE</span>}
            <span>{valid ? formatPresentedMetric(metric).primary : "—"}</span>
          </div>;
        })}
      </section>}
      {machines.length > 0 && selected.length === 0 && (lineFilter || machineFilter || shiftFilter) && <p role="status">No shift occurrences match these filters.</p>}
      {overview.groups.length === 0
        ? <p>No configured machines.</p>
        : showFilters && selected.length > 0 ? <UnifiedShiftResults groups={visibleGroups} /> : visibleGroups.map((group, index) => (
          <ShiftPerformanceGroupView key={`${group.groupName ?? "ungrouped"}-${index}`} group={group} compactEvidence={showFilters} showHeading={overview.groups.length > 1} />
        ))}
      </div>
      <div className="report-section-panel" data-report-section="evidence" data-production-report-print-appendix hidden={showFilters && activeSection !== "evidence"}>
      {selected.length > 0 && <details className={showFilters ? "performance-evidence evidence-summary-card" : "performance-evidence"} aria-label="OEE reporting coverage">
        <summary>OEE reporting coverage</summary>
        <p className="report-scope-note">Counts of exact shift occurrences in the current filters, not a factory-wide OEE average or production total.</p>
        <dl className={showFilters ? "evidence-count-grid" : undefined}>
          <div><dt>Shift occurrences</dt><dd>{selected.length}</dd></div>
          <div><dt>Calculated OEE</dt><dd>{selected.filter(({ shift }) => shift.oee.state === "calculated").length}</dd></div>
          <div><dt>Insufficient evidence</dt><dd>{selected.filter(({ shift }) => shift.oee.state === "insufficient-evidence").length}</dd></div>
          <div><dt>Unavailable</dt><dd>{selected.filter(({ shift }) => shift.oee.state === "unavailable").length}</dd></div>
          <div><dt>Not returned</dt><dd>{selected.filter(({ shift }) => shift.oee.state === "missing").length}</dd></div>
        </dl>
      </details>}
      {selected.length > 0 && <details className={showFilters ? "performance-evidence evidence-summary-card" : "performance-evidence"} aria-label="OEE component evidence coverage">
        <summary>OEE component readiness</summary>
        <p className="report-scope-note">Calculated metrics per exact shift occurrence in the current filters. These counts are not percentages or an OEE average.</p>
        <dl className={showFilters ? "evidence-readiness" : undefined}>{(["availability", "performance", "quality"] as const).map(component => {
          const calculated = selected.filter(({ shift }) => shift[component].state === "calculated").length;
          const insufficient = selected.filter(({ shift }) => shift[component].state === "insufficient-evidence").length;
          const unavailable = selected.filter(({ shift }) => shift[component].state === "unavailable").length;
          const missing = selected.filter(({ shift }) => shift[component].state === "missing").length;
          return <div key={component}>
            <dt>{component === "availability" ? "Availability" : component === "performance" ? "Performance" : "Quality"}</dt>
            <dd>{showFilters && <div className="shift-coverage-bar evidence-readiness-bar" aria-hidden="true">{([ ["calculated", calculated], ["insufficient-evidence", insufficient], ["unavailable", unavailable], ["missing", missing] ] as const).filter(([, count]) => count > 0).map(([state, count]) => <span key={state} data-coverage={state} style={{ flexGrow: count }} />)}</div>}
            {calculated} of {selected.length} calculated · {insufficient} insufficient evidence · {unavailable} unavailable · {missing} not returned</dd>
          </div>;
        })}</dl>
      </details>}
      {selected.length > 0 && <details className={showFilters ? "performance-evidence evidence-summary-card" : "performance-evidence"} aria-label="OEE missing evidence reasons">
        <summary>Reported OEE evidence gaps</summary>
        <p className="report-scope-note">Reason codes from Availability, Performance, and Quality for the current filters. One shift can appear under several reasons; counts are not additive.</p>
        {(() => {
          const reasons = new Map<string, number>();
          for (const { shift } of selected) {
            if (shift.oee.state === "calculated") continue;
            const perShift = new Set<string>();
            for (const component of [shift.availability, shift.performance, shift.quality]) {
              if (component.state === "insufficient-evidence" || component.state === "unavailable")
                perShift.add(component.reasonCode?.trim() || "Reason not provided");
            }
            if (!perShift.size) perShift.add(shift.oee.state === "missing" ? "OEE not returned" : shift.oee.reasonCode?.trim() || "Reason not provided");
            for (const reason of perShift) reasons.set(reason, (reasons.get(reason) ?? 0) + 1);
          }
          return reasons.size > 0
            ? <ul className={showFilters ? "evidence-gap-list" : undefined}>{[...reasons.entries()].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0])).map(([reason, count]) =>
                <li key={reason}>{reason}: {count} shift occurrence(s)</li>)}</ul>
            : <p>No unresolved OEE evidence gaps reported for these shift occurrences.</p>;
        })()}
      </details>}
      {showFilters && selected.length > 0 && <details className={showFilters ? "performance-evidence evidence-summary-card" : "performance-evidence"}>
        <summary>Detailed metric reason codes</summary>
        {selected.map(({ machine, shift }) => {
          const reasons = [shift.availability, shift.utilization, shift.performance, shift.quality, shift.oee]
            .map(metric => ({ metric, text: performanceText(metric, shift) })).filter(({ text }) => text.evidence !== null);
          return reasons.length > 0 && <section className="evidence-reason-card" key={JSON.stringify([machineKey(machine), shift.shift])}>
            <h4>{machine.displayName} · {shift.shift.shiftId} · {formatReportTimestamp(shift.shift.startsAtUtc)}</h4>
            <ul>{reasons.map(({ metric, text }) => <li key={metric.metricKey}>{metricLabel(metric.metricKey)}: {text.primary} — {text.evidence}</li>)}</ul>
          </section>;
        })}
      </details>}
      {showFilters && visibleGroups.flatMap(group => group.machines).map(machine => <MachineEvidence key={machineKey(machine)} machine={machine} compact />)}
      </div>
    </section>
  );
}

function UnifiedShiftResults({ groups }: { readonly groups: readonly ShiftPerformanceGroup[] }) {
  return <section aria-label="Machine shift comparison">
    <h3>Machine shift comparison</h3>
    <div className="performance-table-scroll unified-shift-results" tabIndex={0} role="region" aria-label="Machine shift results">
      <table><thead><tr>{["Machine", "Shift", "Interval (IST)", "Availability", "Utilization", "Performance", "Quality", "OEE"].map(label => <th key={label} scope="col">{label}</th>)}</tr></thead>
        <tbody>{groups.flatMap(group => group.machines.flatMap(machine => machine.shifts.map(shift =>
          <ShiftOccurrenceView key={JSON.stringify([machineKey(machine), shift.shift])} shift={shift} compactEvidence machineName={machine.displayName} groupName={group.groupName} />
        )))}</tbody>
      </table>
    </div>
    {groups.flatMap(group => group.machines.filter(machine => machine.shifts.length === 0).map(machine =>
      <p key={machineKey(machine)}>{machine.displayName}: No authoritative shift occurrences returned.</p>
    ))}
  </section>;
}

function CompactShiftInterval({ shift }: { readonly shift: ShiftPerformanceShift }) {
  const start = formatReportTimestamp(shift.shift.startsAtUtc);
  const end = formatReportTimestamp(shift.shift.endsAtUtc);
  const pattern = /^(\d{2}\/\d{2}\/\d{4}) (\d{2}:\d{2}:\d{2}) IST$/;
  const a = pattern.exec(start), b = pattern.exec(end);
  return <span title={`${start} – ${end}`}><time dateTime={shift.shift.startsAtUtc}>{a ? `${a[1]} ${a[2]}` : start}</time> – <time dateTime={shift.shift.endsAtUtc}>{a && b && a[1] === b[1] ? b[2] : b ? `${b[1]} ${b[2]}` : end}</time></span>;
}

function ShiftPerformanceGroupView({ group, showHeading, compactEvidence }: { readonly group: ShiftPerformanceGroup; readonly showHeading: boolean; readonly compactEvidence: boolean }) {
  return (
    <section aria-label={group.groupName ?? "Ungrouped machines"}>
      {showHeading && <h3>{group.groupName ?? "Ungrouped"}</h3>}
      {group.machines.map(machine => (
        <ShiftPerformanceMachineView
          key={machineKey(machine)}
          machine={machine} compactEvidence={compactEvidence}
        />
      ))}
    </section>
  );
}

function ShiftPerformanceMachineView({ machine, compactEvidence }: { readonly machine: ShiftPerformanceMachine; readonly compactEvidence: boolean }) {
  return (
    <section aria-label={machine.displayName}>
      <h4>{machine.displayName}</h4>
      
      {!compactEvidence && <MachineEvidence machine={machine} compact={false} />}
      {machine.shifts.length === 0
        ? <p>No authoritative shift occurrences returned.</p>
        : (
          <div className="performance-table-scroll" tabIndex={0} role="region" aria-label={`${machine.displayName} shift results`}><table>
            <thead>
              <tr>
                <th scope="col">Shift</th>
                <th scope="col">Interval (IST)</th>
                <th scope="col">Availability</th>
                <th scope="col">Utilization</th>
                <th scope="col">Performance</th>
                <th scope="col">Quality</th>
                <th scope="col">OEE</th>
              </tr>
            </thead>
            <tbody>
              {machine.shifts.map(shift => (
                <ShiftOccurrenceView
                  key={`${shift.shift.shiftScheduleAssignmentId}\u0000${shift.shift.shiftId}\u0000${shift.shift.startsAtUtc}\u0000${shift.shift.endsAtUtc}`}
                  shift={shift} compactEvidence={compactEvidence}
                />
              ))}
            </tbody>
          </table></div>
        )}
    </section>
  );
}

function MachineEvidence({ machine, compact }: { readonly machine: ShiftPerformanceMachine; readonly compact: boolean }) {
  return <details className={compact ? "performance-evidence machine-evidence-card" : "performance-evidence"}>
    <summary>{machine.displayName} evidence and scope</summary>
    <dl className={compact ? "machine-evidence-grid" : undefined}>
      <div><dt>Site</dt><dd>{machine.siteId}</dd></div>
      <div><dt>Production line</dt><dd>{machine.productionLineId}</dd></div>
      <div><dt>Machine</dt><dd>{machine.machineId}</dd></div>
      <div><dt>Processor</dt><dd>{machine.processorId}</dd></div>
    </dl>
    {compact ? <div className="performance-table-scroll" tabIndex={0} role="region" aria-label={`${machine.displayName} shift evidence`}>
      <table><thead><tr>{["Shift", "Interval (UTC)", "Source position", "Source stream", "Shift assignment"].map(label => <th key={label} scope="col">{label}</th>)}</tr></thead>
      <tbody>{machine.shifts.map(shift => <tr key={JSON.stringify(shift.shift)}>
        <th scope="row">{shift.shift.shiftId}</th>
        <td>{shift.shift.startsAtUtc} – {shift.shift.endsAtUtc}</td>
        <td>{shift.sourceRevision?.position ?? "Not returned"}</td>
        <td>{shift.sourceRevision?.streamKey ?? "Not returned"}</td>
        <td>{shift.shift.shiftScheduleAssignmentId}</td>
      </tr>)}</tbody></table>
    </div> : machine.shifts.map(shift => <div key={JSON.stringify(shift.shift)}>
      <strong>{shift.shift.shiftId}</strong>
      <dl><dt>Interval (UTC)</dt><dd>{shift.shift.startsAtUtc} – {shift.shift.endsAtUtc}</dd>
      <dt>Source position</dt><dd>{shift.sourceRevision?.position ?? "Not returned"}</dd>
      <dt>Source stream</dt><dd>{shift.sourceRevision?.streamKey ?? "Not returned"}</dd>
      <dt>Shift assignment</dt><dd>{shift.shift.shiftScheduleAssignmentId}</dd></dl>
    </div>)}
  </details>;
}

function ShiftOccurrenceView({ shift, compactEvidence, machineName, groupName }: { readonly shift: ShiftPerformanceShift; readonly compactEvidence: boolean; readonly machineName?: string; readonly groupName?: string | null }) {
  return (
    <tr>
      {machineName !== undefined && <td><strong>{machineName}</strong>{groupName && <small className="shift-machine-group">{groupName}</small>}</td>}
      <th scope="row">{shift.shift.shiftId}</th>
      <td>{machineName !== undefined ? <CompactShiftInterval shift={shift} /> : <><time dateTime={shift.shift.startsAtUtc}>{formatReportTimestamp(shift.shift.startsAtUtc)}</time> – <time dateTime={shift.shift.endsAtUtc}>{formatReportTimestamp(shift.shift.endsAtUtc)}</time></>}</td>
      <PresentedMetricValue compactEvidence={compactEvidence} shift={shift} metric={shift.availability} />
      <PresentedMetricValue compactEvidence={compactEvidence} shift={shift} metric={shift.utilization} />
      <PresentedMetricValue compactEvidence={compactEvidence} shift={shift} metric={shift.performance} />
      <PresentedMetricValue compactEvidence={compactEvidence} shift={shift} metric={shift.quality} />
      <PresentedMetricValue compactEvidence={compactEvidence} shift={shift} metric={shift.oee} />
    </tr>
  );
}

function PresentedMetricValue({ metric, shift, compactEvidence }: { readonly metric: PresentedMetric; readonly shift: ShiftPerformanceShift; readonly compactEvidence: boolean }) {
  const text = performanceText(metric, shift);
  const friendly = compactEvidence && !text.conflict && (metric.state === "unavailable" || metric.state === "insufficient-evidence")
    ? operationalEvidenceMessage(metric.reasonCode, metric.reasonOperandName) : null;
  const missingLabel = metric.state === "missing" ? `${metricLabel(metric.metricKey)} missing` : undefined;

  return (
    <td aria-label={missingLabel} data-state={text.conflict ? "conflict" : metric.state}>
      {metric.state === "unavailable" || metric.state === "insufficient-evidence"
        ? <strong>{text.primary}</strong>
        : text.primary}
      {text.evidence === null ? null : friendly ? <span title={text.evidence}> — {friendly}</span> : <span> — {text.evidence}</span>}
    </td>
  );
}

function metricLabel(metricKey: PresentedMetric["metricKey"]): string {
  switch (metricKey) {
    case "availability":
      return "Availability";
    case "utilization.elr":
      return "Utilization";
    case "performance":
      return "Performance";
    case "quality":
      return "Quality";
    case "oee":
      return "OEE";
  }
}

function machineKey(machine: ShiftPerformanceMachine): string {
  return JSON.stringify([machine.machineId, machine.processorId]);
}

// Presentation guard only: retain the reported value as evidence, never clamp or recalculate.
export function performanceText(metric: PresentedMetric, shift: ShiftPerformanceShift) {
  const availability = shift.availability;
  const invalidAvailability = availability.state === "calculated" && availability.unit.toLowerCase() === "ratio"
    && ratioAboveOne(String(availability.value));
  if (invalidAvailability && (metric.metricKey === "availability" || (metric.metricKey === "oee" && metric.state === "calculated"))) {
    return { primary: "Evidence conflict", evidence: metric.metricKey === "availability"
      ? `Reported ${formatPresentedMetric(metric).primary}; Availability exceeds 100%.`
      : `Reported OEE ${formatPresentedMetric(metric).primary}; Availability exceeds 100%.`, conflict: true };
  }
  return { ...formatPresentedMetric(metric), conflict: false };
}

function ratioAboveOne(value: string): boolean {
  const match = /^(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$/.exec(value);
  if (!match) return false;
  const digits = `${match[1]}${match[2] ?? ""}`.replace(/^0+/, "");
  if (!digits) return false;
  const decimalIndex = BigInt(digits.length) + BigInt(match[3] ?? "0") - BigInt((match[2] ?? "").length);
  return decimalIndex > 1n || (decimalIndex === 1n && (digits[0]! > "1" || /[1-9]/.test(digits.slice(1))));
}
