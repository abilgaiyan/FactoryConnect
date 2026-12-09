import { PlanningScheduleEditor } from "./PlanningScheduleEditor.tsx";
import { useCatalogPage, CatalogPagination } from "./CatalogPagination.tsx";
import { useEffect, useState } from "react";
import { isCommissioningSnapshot, type CommissioningField } from "./CommissioningPage.tsx";

function group(fields: CommissioningField[], pattern: RegExp) {
  const rows = new Map<string, Record<string, string | null>>();
  for (const field of fields) {
    const match = pattern.exec(field.path);
    if (!match) continue;
    const key = match[1]!, name = match[2]!;
    const row = rows.get(key) ?? {};
    row[name] = field.value;
    rows.set(key, row);
  }
  return [...rows.entries()];
}

export function ScheduleMaster() {
  const [fields, setFields] = useState<CommissioningField[] | null>(null);
  const [error, setError] = useState(false);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    setFields(null); setError(false);
    void (async () => {
      try {
        const response = await fetch("/api/commissioning/v1/snapshot", { signal: controller.signal, cache: "no-store", redirect: "error" });
        if (!response.ok) throw Error("Unavailable");
        const data: unknown = await response.json();
        if (!isCommissioningSnapshot(data) || data.configuration.status !== "captured-file-only") throw Error("Unavailable");
        if (!controller.signal.aborted) setFields(data.configuration.fields);
      } catch { if (!controller.signal.aborted) setError(true); }
    })();
    return () => controller.abort();
  }, [attempt]);
  const shifts = group(fields ?? [], /^(ProductionProcessing:ShiftSchedules:\d+):([^:]+)$/);
  const breaks = group(fields ?? [], /^(ProductionProcessing:(?:Machines:\d+:)?PlannedProduction(?:Assignments)?(?::\d+)?:BreakWindows:\d+):([^:]+)$/);
  const [search, setSearch] = useState("");
  const [preview, setPreview] = useState<{ name: string; start: string; end: string; effective: string } | null>(null);
  const minutes = (value: string) => { const [h, m] = value.split(":").map(Number); return (h ?? 0) * 60 + (m ?? 0); };
  const duration = preview ? (minutes(preview.end) - minutes(preview.start) + 1440) % 1440 : 0;
  const shiftPage = useCatalogPage(shifts, (entry, query) => Object.values(entry[1]).some(value => value?.toLowerCase().includes(query)), () => true);
  const breakPage = useCatalogPage(breaks, (entry, query) => [entry[0], ...Object.values(entry[1])].some(value => value?.toLowerCase().includes(query)), () => true);
  return <section aria-label="Shift and break master">
    <h2>Shift and break master</h2>
    <PlanningScheduleEditor />
    <p>Read-only captured configuration. These values do not establish runtime activation or historical roster coverage.</p>
    <button type="button" onClick={() => setPreview({ name: "", start: "07:30", end: "16:00", effective: "" })}>Preview new shift</button>
    {preview && <section aria-label="Shift draft preview"><h3>New shift preview</h3><p>Unsaved preview only. No runtime schedule or database changes are made.</p><form onSubmit={event => event.preventDefault()}>
      <label>Shift name<input value={preview.name} maxLength={100} onChange={event => setPreview({ ...preview, name: event.currentTarget.value })} /></label>
      <label>Local start<input type="time" required value={preview.start} onChange={event => setPreview({ ...preview, start: event.currentTarget.value })} /></label>
      <label>Local end<input type="time" required value={preview.end} onChange={event => setPreview({ ...preview, end: event.currentTarget.value })} /></label>
      <label>Effective from<input type="date" required value={preview.effective} onChange={event => setPreview({ ...preview, effective: event.currentTarget.value })} /></label>
      <p role="status">{!preview.start || !preview.end || duration === 0 ? "Start and end must be different valid times." : `Duration: ${Math.floor(duration / 60)}h ${duration % 60}m${preview.end < preview.start ? " (overnight)" : ""}`}</p>
      <button type="button" onClick={() => setPreview(null)}>Close preview</button>
    </form></section>}
    <button type="button" onClick={() => setAttempt(value => value + 1)}>Refresh schedules</button>
    {error ? <p role="alert">Captured schedule configuration unavailable.</p> : fields === null ? <p role="status">Loading schedules…</p> : <>
      <div className="administration-toolbar"><label>Search schedules<input type="search" value={search} onChange={event => { const value = event.currentTarget.value; setSearch(value); shiftPage.search(value); breakPage.search(value); }} /></label><label>Rows per page<select value={shiftPage.size} onChange={event => { const size = Number(event.currentTarget.value); shiftPage.resize(size); breakPage.resize(size); }}>{[25,50,100].map(size => <option key={size}>{size}</option>)}</select></label></div>
      <h3>Shift assignments</h3>
      {shiftPage.total === 0 ? <p>No shift assignments returned.</p> : <div className="activity-table-scroll"><table><thead><tr><th>Shift</th><th>Assignment</th><th>Site / line</th><th>Local start</th><th>Local end</th><th>Time zone</th><th>Effective from / to</th></tr></thead><tbody>
      {shiftPage.rows.map(([key, row]) => <tr key={key}><td>{row.Name ?? row.ShiftId ?? "Unknown"}</td><td>{row.AssignmentId ?? "Unknown"}</td><td>{row.SiteId ?? "Unknown"} / {row.ProductionLineId ?? "Not specified"}</td><td>{row.StartsAtLocal ?? "Unknown"}</td><td>{row.EndsAtLocal ?? "Unknown"}</td><td>{row.TimeZoneId ?? "Unknown"}</td><td>{row.EffectiveFrom ?? "Unknown"} / {row.EffectiveTo ?? "Not specified"}</td></tr>)}
      </tbody></table></div>}
      <CatalogPagination catalog={shiftPage} />
      <h3>Configured break windows</h3>
      {breakPage.total === 0 ? <p>No explicit break windows returned. This does not establish zero planned breaks.</p> : <div className="activity-table-scroll"><table><thead><tr><th>Configuration scope</th><th>Local start</th><th>Local end</th><th>Day offset</th></tr></thead><tbody>
      {breakPage.rows.map(([key, row]) => <tr key={key}><td>{key}</td><td>{row.StartsAtLocal ?? "Unknown"}</td><td>{row.EndsAtLocal ?? "Unknown"}</td><td>{row.StartDayOffset ?? "Not specified"}</td></tr>)}
      </tbody></table></div>}
      <CatalogPagination catalog={breakPage} />
      <p>Break windows are not automatically attributed to a shift on this screen. Captured configuration remains read-only.</p>
    </>}
  </section>;
}
