import { useEffect, useState } from "react";

type Site = { id: string; displayName: string; code: string };
type BreakWindow = { start: string; end: string; startDayOffset?: number | null };
type Shift = { name: string; start: string; end: string; breaks: BreakWindow[]; shiftId?: string | null; assignmentId?: string | null; productionLineId?: string | null; machineId?: string | null; timeZoneId?: string | null; effectiveFrom?: string | null; effectiveTo?: string | null };
type Revision = { revisionId: string; effectiveFrom: string; shifts: Shift[] };
const time = (value: string) => value.slice(0, 5);
const wireTime = (value: string) => value.length === 5 ? value + ":00" : value;

async function read<T>(url: string, signal: AbortSignal): Promise<T> {
  const response = await fetch(url, { signal, cache: "no-store", redirect: "error" });
  if (!response.ok) throw Error("Request failed");
  return await response.json() as T;
}

export function PlanningScheduleEditor() {
  const [sites, setSites] = useState<Site[]>([]);
  const [site, setSite] = useState("");
  const [sitePage, setSitePage] = useState(1);
  const [moreSites, setMoreSites] = useState(false);
  const [siteError, setSiteError] = useState(false);
  const [revisions, setRevisions] = useState<Revision[] | null>(null);
  const [offset, setOffset] = useState(0);
  const [refresh, setRefresh] = useState(0);
  const [draft, setDraft] = useState<Shift[] | null>(null);
  const [effective, setEffective] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [loadError, setLoadError] = useState(false);
  const url = "/api/admin/v1/sites/" + encodeURIComponent(site) + "/planning-schedules";

  useEffect(() => {
    const controller = new AbortController();
    setSiteError(false);
    void read<{ items: Site[]; hasMore: boolean }>("/api/admin/v1/organization/sites?active=true&pageSize=50&page=" + sitePage, controller.signal)
      .then(data => { if (!controller.signal.aborted) { setSites(data.items); setMoreSites(data.hasMore); } })
      .catch(() => { if (!controller.signal.aborted) setSiteError(true); });
    return () => controller.abort();
  }, [sitePage]);

  useEffect(() => {
    const controller = new AbortController();
    setRevisions(null); setLoadError(false);
    if (site) void read<Revision[]>(url + "?pageSize=25&offset=" + offset, controller.signal)
      .then(data => { if (!controller.signal.aborted) setRevisions(data); })
      .catch(() => { if (!controller.signal.aborted) setLoadError(true); });
    return () => controller.abort();
  }, [site, url, offset, refresh]);

  function changeShift(index: number, patch: Partial<Shift>) {
    setDraft(previous => previous?.map((shift, i) => i === index ? { ...shift, ...patch } : shift) ?? null);
  }

  async function save() {
    if (!draft || !site || !effective || busy) return;
    setBusy(true); setMessage("");
    try {
      const response = await fetch(url, { method: "POST", redirect: "error", headers: { "Content-Type": "application/json", "X-FC-Request": "create-planning-schedule" },
        body: JSON.stringify({ effectiveFrom: effective, shifts: draft.map(shift => ({ ...shift, start: wireTime(shift.start), end: wireTime(shift.end), breaks: shift.breaks.map(window => ({ ...window, start: wireTime(window.start), end: wireTime(window.end) })) })) }) });
      if (!response.ok) throw Error("Save rejected (" + response.status + ")");
      setDraft(null); setOffset(0); setRefresh(value => value + 1); setMessage("Schedule revision saved. Runtime activation is unchanged.");
    } catch (error) { setMessage(error instanceof Error ? error.message : "Save failed"); }
    finally { setBusy(false); }
  }

  return <section aria-label="SQL planning schedules">
    <h3>Saved schedule revisions</h3>
    <p>Saving creates a new revision, not a runtime activation.</p>
    {siteError && <p role="alert">Site catalog unavailable.</p>}
    <label>Site<select value={site} disabled={busy || draft !== null} onChange={event => { setSite(event.currentTarget.value); setOffset(0); setMessage(""); }}>
      <option value="">Select site</option>{sites.map(item => <option key={item.id} value={item.id}>{item.code} — {item.displayName}</option>)}
    </select></label>
    <button type="button" disabled={sitePage === 1 || busy || draft !== null} onClick={() => { setSite(""); setSitePage(value => value - 1); }}>Previous sites</button>
    <button type="button" disabled={!moreSites || busy || draft !== null} onClick={() => { setSite(""); setSitePage(value => value + 1); }}>Next sites</button>
    {site && <><button type="button" disabled={busy || draft !== null || revisions === null} onClick={() => { setDraft([]); setEffective(""); setMessage(""); }}>New schedule revision</button>
      {loadError ? <p role="alert">Saved schedules unavailable.</p> : revisions === null ? <p role="status">Loading saved schedules…</p> : <>
        {revisions.length === 0 && <p>No saved revisions on this page.</p>}
        <table><thead><tr><th>Effective from</th><th>Shifts</th><th>Action</th></tr></thead><tbody>{revisions.map(revision => <tr key={revision.revisionId}><td>{revision.effectiveFrom}</td><td>{revision.shifts.map(shift => shift.name + " " + time(shift.start) + "–" + time(shift.end)).join(", ")}</td><td><button type="button" disabled={busy || draft !== null} onClick={() => { setDraft(revision.shifts); setEffective(revision.effectiveFrom); setMessage(""); }}>Edit as new revision</button></td></tr>)}</tbody></table>
        <button type="button" disabled={offset === 0 || busy || draft !== null} onClick={() => setOffset(value => Math.max(0, value - 25))}>Previous revisions</button>
        <button type="button" disabled={revisions.length < 25 || busy || draft !== null} onClick={() => setOffset(value => value + 25)}>Next revisions</button>
      </>}
    </>}
    {draft && <form onSubmit={event => { event.preventDefault(); void save(); }}>
      <fieldset disabled={busy}><legend>Schedule revision editor</legend>
        <label>Revision effective from<input type="date" required value={effective} onChange={event => setEffective(event.currentTarget.value)} /></label>
        {draft.map((shift, index) => <fieldset key={index}><legend>Shift {index + 1}</legend>
          <label>Name<input required maxLength={100} value={shift.name} onChange={event => changeShift(index, { name: event.currentTarget.value })} /></label>
          <label>Start<input type="time" required value={time(shift.start)} onChange={event => changeShift(index, { start: event.currentTarget.value })} /></label>
          <label>End<input type="time" required value={time(shift.end)} onChange={event => changeShift(index, { end: event.currentTarget.value })} /></label>
          <p>{shift.productionLineId ?? "Site scope"} {shift.machineId ?? ""} {shift.timeZoneId ?? ""}</p>
          {shift.breaks.map((window, i) => <div key={i}>
            <label>Break start<input type="time" required value={time(window.start)} onChange={event => changeShift(index, { breaks: shift.breaks.map((b, j) => j === i ? { ...b, start: event.currentTarget.value } : b) })} /></label>
            <label>Break end<input type="time" required value={time(window.end)} onChange={event => changeShift(index, { breaks: shift.breaks.map((b, j) => j === i ? { ...b, end: event.currentTarget.value } : b) })} /></label>
            <label>Break start day<select value={window.startDayOffset ?? ""} onChange={event => changeShift(index, { breaks: shift.breaks.map((b, j) => j === i ? { ...b, startDayOffset: event.currentTarget.value === "" ? null : Number(event.currentTarget.value) } : b) })}><option value="">Infer</option><option value="0">Shift start day</option><option value="1">Following day</option></select></label>
            <button type="button" onClick={() => changeShift(index, { breaks: shift.breaks.filter((_, j) => j !== i) })}>Remove break</button>
          </div>)}
          <button type="button" onClick={() => changeShift(index, { breaks: [...shift.breaks, { start: "", end: "" }] })}>Add break</button>
          <button type="button" onClick={() => setDraft(draft.filter((_, i) => i !== index))}>Remove shift</button>
        </fieldset>)}
        <button type="button" disabled={draft.length >= 24} onClick={() => setDraft([...draft, { name: "", start: "", end: "", breaks: [] }])}>Add shift</button>
        <button type="submit" disabled={draft.length === 0}>Save revision</button>
        <button type="button" onClick={() => setDraft(null)}>Cancel</button>
      </fieldset>
    </form>}
    {message && <p role="status">{message}</p>}
  </section>;
}
