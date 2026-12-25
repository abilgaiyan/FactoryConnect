import { useState } from "react";
import { ProductionReportFilters, ProductionReportActions } from "./ProductionReportHeader.ts";
import { formatRatioAsPercentage } from "../application/production-day-metric-formatting.ts";
import { dailyReportCsv } from "./daily-report-csv.ts";
import { formatReportDate, formatReportTimestamp } from "./date-formatting.ts";
import type { DailyReportLifecycleState } from "../application/daily-report-lifecycle.ts";
import type {
  DailyReportCell,
  DailyReportMachine,
  DailyReportModel,
  DailyReportShift,
} from "./daily-report-model.ts";
import {
  canPrintDailyReportState,
  filterDailyReportModel,
  summarizeDailyReportOee,
  visibleDailyReportModel,
} from "./daily-report-page-policy.ts";

const metricLabels = {
  availability: "Availability",
  "utilization.elr": "Utilization",
  performance: "Performance",
  quality: "Quality",
  oee: "OEE",
} as const;

export interface DailyReportPageProps {
  readonly productionDay: string;
  readonly state: DailyReportLifecycleState;
  readonly refresh: () => Promise<void>;
  readonly print?: () => void;
}

export function DailyReportPage({
  productionDay,
  state,
  refresh,
  print = () => window.print(),
}: DailyReportPageProps) {
  const visibleModel = visibleDailyReportModel(state);
  const [selectedLine, setSelectedLine] = useState("");
  const [selectedMachine, setSelectedMachine] = useState("");
  const [selectedShift, setSelectedShift] = useState("");
  const allMachines = visibleModel?.groups.flatMap(group => group.machines) ?? [];
  const lines = [...new Set(allMachines.map(machine => machine.productionLineId))].sort();
  const line = lines.includes(selectedLine) ? selectedLine : "";
  const machines = allMachines.filter(machine => line === "" || machine.productionLineId === line);
  const machine = machines.some(item => item.machineId === selectedMachine) ? selectedMachine : "";
  const shifts = [...new Set(machines
    .filter(item => machine === "" || item.machineId === machine)
    .flatMap(item => item.shifts.map(shift => shift.shift.shiftId)))].sort();
  const shift = shifts.includes(selectedShift) ? selectedShift : "";
  const filteredModel = visibleModel === null ? null : filterDailyReportModel(visibleModel, line, machine, shift);

  function exportCsv() {
    if (filteredModel === null || !canPrintDailyReportState(state)) return;
    const url = URL.createObjectURL(new Blob([dailyReportCsv(filteredModel, shift === "")], { type: "text/csv;charset=utf-8" }));
    const anchor = document.createElement("a");
    anchor.href = url;
    anchor.download = "factoryconnect-daily-report.csv";
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
    URL.revokeObjectURL(url);
  }

  return (
    <div className="daily-report-page">
      <p className="daily-report-controls">Production day: <time dateTime={productionDay}>{formatReportDate(productionDay)}</time></p>
        <ProductionReportFilters className="daily-report-filters" label="Daily report filters">
          <label>
            Production line
            <select disabled={visibleModel === null} value={line} onChange={event => { setSelectedLine(event.target.value); setSelectedMachine(""); setSelectedShift(""); }}>
              <option value="">All production lines</option>
              {lines.map(value => <option key={value} value={value}>{value}</option>)}
            </select>
          </label>
          <label>
            Machine
            <select disabled={visibleModel === null} value={machine} onChange={event => { setSelectedMachine(event.target.value); setSelectedShift(""); }}>
              <option value="">All machines</option>
              {machines.map(item => <option key={item.processorId + ":" + item.machineId} value={item.machineId}>{item.displayName}</option>)}
            </select>
          </label>
          <label>
            Shift
            <select disabled={visibleModel === null} value={shift} onChange={event => setSelectedShift(event.target.value)}>
              <option value="">All shifts</option>
              {shifts.map(value => <option key={value} value={value}>{value}</option>)}
            </select>
          </label>
        </ProductionReportFilters>

      <ProductionReportActions className="daily-report-controls" label="Daily report actions">
        <button
          type="button"
          disabled={state.kind === "loading" || state.kind === "refreshing"}
          onClick={() => { void refresh(); }}
        >
          Refresh
        </button>
        <button type="button" disabled={!canPrintDailyReportState(state) || filteredModel === null} onClick={exportCsv}>
          Export CSV
        </button>
        <button
          type="button"
          disabled={!canPrintDailyReportState(state)}
          onClick={() => print()}
        >
          Print
        </button>
      </ProductionReportActions>

      <DailyReportLifecycleMessage state={state} />

      {filteredModel === null
        ? null
        : <DailyReportDocument model={filteredModel} productionDay={productionDay} shiftFiltered={shift !== ""} />}
    </div>
  );
}

function DailyReportLifecycleMessage({ state }: { readonly state: DailyReportLifecycleState }) {
  switch (state.kind) {
    case "idle":
      return null;
    case "loading":
      return <p role="status">Loading Daily Report…</p>;
    case "refreshing":
      return <p role="status">Refreshing Daily Report. The displayed report is from the previous successful retrieval and cannot be printed.</p>;
    case "success":
      return null;
    case "invalid-selection":
      return <p role="alert">The selected production day is not a valid report date.</p>;
    case "roster-prerequisite-failure":
      return <p role="alert">Shift roster coverage is required before this Daily Report can be generated.</p>;
    case "reporting-failure":
      return <p role="alert">Reporting data could not be loaded. Any displayed report is stale and cannot be printed.</p>;
    case "presentation-contract-failure":
      return <p role="alert">Reporting data did not satisfy the Daily Report presentation contract. Any displayed report is stale and cannot be printed.</p>;
    case "invalid-request":
      return <p role="alert">The Daily Report request was rejected. Any displayed report is stale and cannot be printed.</p>;
  }
}

function DailyReportDocument({
  model,
  productionDay,
  shiftFiltered,
}: {
  readonly model: DailyReportModel;
  readonly productionDay: string;
  readonly shiftFiltered: boolean;
}) {
  return (
    <article className="daily-report-document" aria-labelledby="daily-report-document-title">
      <header className="daily-report-document-header">
        <p>FactoryConnect</p>
        <h2 id="daily-report-document-title">Daily Report</h2>
        <p>Production day: <time dateTime={productionDay}>{formatReportDate(productionDay)}</time></p>
      </header>

      <DailyReportOeeSummary model={model} shiftFiltered={shiftFiltered} />
      <DailyReportComparison model={model} shiftFiltered={shiftFiltered} />

      {model.groups.length === 0
        ? <p>No configured reporting sources.</p>
        : model.groups.map((group, groupIndex) => (
            <section
              className="daily-report-group"
              key={`${group.groupName ?? "ungrouped"}-${groupIndex}`}
              aria-label={group.groupName ?? "Ungrouped machines"}
            >
              {model.groups.length > 1 && <h3>{group.groupName ?? "Ungrouped"}</h3>}
              {group.machines.map(machine => (
                <DailyReportMachineSection key={`${machine.processorId}:${machine.machineId}`} machine={machine} shiftFiltered={shiftFiltered} />
              ))}
            </section>
          ))}
    </article>
  );
}

function DailyReportOeeSummary({ model, shiftFiltered }: { readonly model: DailyReportModel; readonly shiftFiltered: boolean }) {
  const summary = summarizeDailyReportOee(model, shiftFiltered);
  return (
    <section className="daily-report-summary" aria-label="OEE evidence summary">
      <h3>OEE reporting coverage</h3>
      <p>{shiftFiltered ? "Selected shift occurrences" : "Production-day machine reports"} · {summary.machines} machines</p>
      <dl>
        <div><dt>Calculated</dt><dd>{summary.calculated}</dd></div>
        <div><dt>Unavailable</dt><dd>{summary.unavailable}</dd></div>
        <div><dt>Insufficient evidence</dt><dd>{summary.insufficientEvidence}</dd></div>
        <div><dt>Missing</dt><dd>{summary.missing}</dd></div>
      </dl>
      <p>Coverage counts only. No combined or average OEE is inferred from these results.</p>
    </section>
  );
}

function DailyReportComparison({ model, shiftFiltered }: { readonly model: DailyReportModel; readonly shiftFiltered: boolean }) {
  const rows = model.groups.flatMap(group => group.machines.flatMap(machine => {
    const scopes = shiftFiltered
      ? machine.shifts.map(shift => ({ label: `${machine.displayName} · ${shift.shift.shiftId} · ${formatReportTimestamp(shift.shift.startsAtUtc)}`, cells: shift.cells }))
      : [{ label: machine.displayName, cells: machine.productionDayCells }];
    return scopes.map(scope => ({ ...scope, source: `${machine.machineId} / ${machine.processorId}` }));
  }));
  if (rows.length === 0) return null;
  return (
    <section className="daily-report-comparison" aria-label="Reported OEE comparison">
      <h3>{shiftFiltered ? "Selected shift OEE comparison" : "Reported daily OEE comparison (provisional)"}</h3>
      <p>Reported values only. Missing evidence is not zero. Bars use a common 0–100% scale; values outside that range are shown without a bar.</p>
      {rows.map((row, index) => {
        const cell = row.cells.find(item => item.metricKey === "oee");
        const ratio = cell?.state === "calculated" && cell.unit.toLowerCase() === "ratio" ? Number(cell.value) : null;
        const label = cell?.state === "calculated"
          ? cell.unit.toLowerCase() === "ratio" ? `${formatRatioAsPercentage(cell.value)}%` : `${String(cell.value)} ${cell.unit}`
          : cell?.state === "unavailable" ? "Unavailable" : cell?.state === "insufficient-evidence" ? "Insufficient evidence" : "Missing";
        return <div className="daily-report-comparison-row" key={`${row.source}:${index}`}>
          <span title={row.source}>{row.label}</span>
          {ratio !== null && Number.isFinite(ratio) && ratio >= 0 && ratio <= 1
            ? <meter min={0} max={1} value={ratio} aria-label={`${row.label} reported OEE`} />
            : <span>No comparable bar</span>}
          <strong>{label}</strong>
        </div>;
      })}
    </section>
  );
}

function DailyReportMachineSection({ machine, shiftFiltered }: { readonly machine: DailyReportMachine; readonly shiftFiltered: boolean }) {
  return (
    <section className="daily-report-machine" aria-labelledby={`daily-report-machine-${machine.processorId}-${machine.machineId}`}>
      <h4 id={`daily-report-machine-${machine.processorId}-${machine.machineId}`}>{machine.displayName}</h4>
      <p>Production line: {machine.productionLineId}</p>

      {!shiftFiltered && <><h5>Production day</h5>
      <MetricTable showHistoricalVerification cells={machine.productionDayCells} caption={`${machine.displayName} production-day metrics`} /></>}

      <h5>Shifts</h5>
      {machine.shifts.length === 0
        ? <p>No roster-owned shift occurrences.</p>
        : machine.shifts.map((shift, index) => (
            <DailyReportShiftSection
              key={`${shift.shift.shiftScheduleAssignmentId}:${shift.shift.shiftId}:${shift.shift.startsAtUtc}:${index}`}
              shift={shift}
            />
          ))}
    </section>
  );
}

function DailyReportShiftSection({ shift }: { readonly shift: DailyReportShift }) {
  return (
    <section className="daily-report-shift">
      <h6>{shift.shift.shiftId}</h6>
      <p>
        <time dateTime={shift.shift.startsAtUtc}>{formatReportTimestamp(shift.shift.startsAtUtc)}</time>
        {" – "}
        <time dateTime={shift.shift.endsAtUtc}>{formatReportTimestamp(shift.shift.endsAtUtc)}</time>
      </p>
      <MetricTable cells={shift.cells} caption={`${shift.shift.shiftId} metrics`} />
    </section>
  );
}

function MetricTable({ cells, caption, showHistoricalVerification = false }: { readonly cells: readonly DailyReportCell[]; readonly caption: string; readonly showHistoricalVerification?: boolean }) {
  return (
    <table className="daily-report-metrics">
      <caption>{caption}</caption>
      <thead>
        <tr>
          {cells.map(cell => <th scope="col" key={cell.metricKey}>{metricLabels[cell.metricKey]}</th>)}
        </tr>
      </thead>
      <tbody>
        <tr>
          {cells.map(cell => <td key={cell.metricKey}><DailyReportCellValue cell={cell} />{showHistoricalVerification && cell.state !== "missing" && <><br /><span>Historical verification: {cell.historicalVerificationStatus === "Verified" ? "Verified" : cell.historicalVerificationStatus === "Pending" ? "Pending" : "Not assessed"}</span></>}</td>)}
        </tr>
      </tbody>
    </table>
  );
}

function DailyReportCellValue({ cell }: { readonly cell: DailyReportCell }) {
  switch (cell.state) {
    case "calculated":
      return <><strong>Calculated</strong><br />{String(cell.value)} {cell.unit}</>;
    case "unavailable":
      return <><strong>Unavailable</strong>{renderReason(cell.reasonCode, cell.reasonOperandName)}</>;
    case "insufficient-evidence":
      return <><strong>Insufficient evidence</strong>{renderReason(cell.reasonCode, cell.reasonOperandName)}</>;
    case "missing":
      return <strong>Missing</strong>;
  }
}

function renderReason(reasonCode: string | null, reasonOperandName: string | null) {
  if (reasonCode === null && reasonOperandName === null) {
    return null;
  }

  const reason = [reasonCode, reasonOperandName].filter(value => value !== null).join(" · ");
  return <><br /><span>Reason: {reason}</span></>;
}
