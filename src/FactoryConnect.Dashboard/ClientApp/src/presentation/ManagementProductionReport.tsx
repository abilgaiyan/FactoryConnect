import { useEffect, useState } from "react";
import { readShiftTargetAchievement } from "./SupervisorTargetAchievement.tsx";
import type { ShiftPerformanceMachine, ShiftPerformanceShift } from "./shift-performance-model.ts";

type Occurrence = { machine: ShiftPerformanceMachine; shift: ShiftPerformanceShift };
type Result = Awaited<ReturnType<typeof readShiftTargetAchievement>>["result"];
const pageSize = 10;
export function ManagementProductionReport({ occurrences }: { readonly occurrences: readonly Occurrence[] }) {
  const [page, setPage] = useState(0);
  const [attempt, setAttempt] = useState(0);
  const [loaded, setLoaded] = useState<{ key: string; rows: Result[] }>();
  const key = JSON.stringify([page, attempt, occurrences.map(({machine, shift}) => [machine.machineId, shift.shift])]);
  useEffect(() => {
    if (!attempt) return;
    const controller = new AbortController();
    const visible = occurrences.slice(page * pageSize, (page + 1) * pageSize);
    void (async () => {
      const rows: Result[] = [];
      for (const {machine, shift} of visible) {
        if (controller.signal.aborted) return;
        try {
          rows.push((await readShiftTargetAchievement(machine, shift, controller.signal)).result);
        } catch {
          rows.push({state: "unavailable", reason: "ReadFailed"});
        }
      }
      if (!controller.signal.aborted) setLoaded({key, rows});
    })();
    return () => controller.abort();
  }, [key]);
  const visible = occurrences.slice(page * pageSize, (page + 1) * pageSize);
  const rows = loaded?.key === key ? loaded.rows : undefined;
  return <section aria-label="Management production report">
    <h3>Shift production report</h3>
    <p>Selected machine and shift occurrences. Accepted production is not necessarily good quantity. Missing evidence is not zero.</p>
    <button type="button" onClick={() => setAttempt(n => n + 1)}>{attempt ? "Refresh production report" : "Load production report"}</button>
    {attempt > 0 && !rows && <p role="status">Loading production report…</p>}
    {rows && <table><thead><tr><th>Machine</th><th>Shift</th><th>Planned</th><th>Accepted</th><th>Achievement</th></tr></thead>
      <tbody>{visible.map(({machine, shift}, i) => {
        const row = rows[i];
        return <tr key={JSON.stringify([machine.machineId, shift.shift])}><td>{machine.displayName}</td><td>{shift.shift.shiftId} · {shift.shift.startsAtUtc}</td>
          {row?.state === "calculated" ? <><td>{row.target}</td><td>{row.acceptedActual}</td><td>{row.percent.toFixed(1)}%</td></> :
            <td colSpan={3}>Unavailable: {row?.state === "unavailable" ? row.reason : "Missing evidence"}</td>}</tr>;
      })}</tbody></table>}
    <p>Page {page + 1} of {Math.max(1, Math.ceil(occurrences.length / pageSize))}</p>
    <button type="button" disabled={page === 0} onClick={() => setPage(n => n - 1)}>Previous production page</button>
    <button type="button" disabled={(page + 1) * pageSize >= occurrences.length} onClick={() => setPage(n => n + 1)}>Next production page</button>
  </section>;
}
