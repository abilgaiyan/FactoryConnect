import { useEffect, useState, type FormEvent } from "react";
import { SupervisorLocalReviewPanel } from "./SupervisorLocalReviewPanel";
import { SupervisorAcceptedIdealTime } from "./SupervisorAcceptedIdealTime";
import { SupervisorDeclaredIdealTime } from "./SupervisorDeclaredIdealTime";
import { SupervisorProductionAuthority } from "./SupervisorProductionAuthority";
import { SupervisorEntryReadiness } from "./SupervisorEntryReadiness";

type Entry = {
  entryId: string; machineId: string; shiftScheduleAssignmentId: string; shiftId: string;
  shiftStartsAtUtc: string; shiftEndsAtUtc: string; productionOrder: string;
  partNumber: string; operation: string; note: string | null;
  enteredBy: string; recordedAtUtc: string; goodQuantity: number | null; rejectedQuantity: number | null;
};
type Scope = { machineId: string; shiftScheduleAssignmentId: string; shiftId: string; startsAtUtc: string; endsAtUtc: string };

// Retain unresolved submissions across workspace navigation in this browser runtime.
const activeSubmissions = new Set<string>();
const unresolvedEntries = new Map<string, { id: string; order: string; part: string; operation: string; note: string; good: string; rejected: string }>();

export function SupervisorLocalEntryForm({ scope, workspaceView, onOpenReviews }: { readonly scope: Scope; readonly workspaceView?: "production" | "reviews" | "hidden"; readonly onOpenReviews?: () => void }) {
  const scopeKey = JSON.stringify([scope.machineId, scope.shiftScheduleAssignmentId, scope.shiftId, scope.startsAtUtc, scope.endsAtUtc]);
  const unresolved = unresolvedEntries.get(scopeKey);
  const [view, setView] = useState<"list" | "new">(unresolved ? "new" : "list");
  const [page, setPage] = useState(0);
  const [reviewSelected, setReviewSelected] = useState(false);
  const [entries, setEntries] = useState<Entry[]>([]);
  const [entriesReadState, setEntriesReadState] = useState<"loading" | "ready" | "error">("loading");
  const [order, setOrder] = useState(unresolved?.order ?? "");
  const [part, setPart] = useState(unresolved?.part ?? "");
  const [operation, setOperation] = useState(unresolved?.operation ?? "");
  const [masterParts, setMasterParts] = useState<{partNumber: string; displayName: string}[]>([]);
  const [masterOperations, setMasterOperations] = useState<{operationCode: string; displayName: string}[]>([]);
  const [partPage, setPartPage] = useState(0);
  const [operationPage, setOperationPage] = useState(0);
  const [masterPart, setMasterPart] = useState("");
  const [partError, setPartError] = useState("");
  const [operationError, setOperationError] = useState("");
  const [partLoading, setPartLoading] = useState(true);
  const [operationLoading, setOperationLoading] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    setPartLoading(true); setMasterParts([]); setPartError("");
    void fetch("/api/supervisor/v1/parts?offset=" + partPage * 25 + "&limit=25", {signal: controller.signal, cache: "no-store", redirect: "error"})
      .then(async response => {
        if (!response.ok) throw new Error("Part master unavailable (HTTP " + response.status + ")");
        const data: unknown = await response.json();
        if (!Array.isArray(data) || !data.every(p => p && typeof p.partNumber === "string" && typeof p.displayName === "string" && p.isActive === true)) throw new Error("Invalid part master response");
        if (!controller.signal.aborted) setMasterParts(data);
      }).catch(e => { if (!controller.signal.aborted) setPartError(String(e)); })
      .finally(() => { if (!controller.signal.aborted) setPartLoading(false); });
    return () => controller.abort();
  }, [partPage]);
  useEffect(() => {
    if (!masterPart) return;
    const controller = new AbortController();
    setOperationLoading(true); setMasterOperations([]); setOperationError("");
    void fetch("/api/supervisor/v1/operations?partNumber=" + encodeURIComponent(masterPart) + "&offset=" + operationPage * 25 + "&limit=25", {signal: controller.signal, cache: "no-store", redirect: "error"})
      .then(async response => {
        if (!response.ok) throw new Error("Operation master unavailable (HTTP " + response.status + ")");
        const data: unknown = await response.json();
        if (!Array.isArray(data) || !data.every(o => o && o.partNumber === masterPart && typeof o.operationCode === "string" && typeof o.displayName === "string" && o.isActive === true)) throw new Error("Invalid operation master response");
        if (!controller.signal.aborted) setMasterOperations(data);
      }).catch(e => { if (!controller.signal.aborted) setOperationError(String(e)); })
      .finally(() => { if (!controller.signal.aborted) setOperationLoading(false); });
    return () => controller.abort();
  }, [masterPart, operationPage]);
  const [note, setNote] = useState(unresolved?.note ?? "");
  const [good, setGood] = useState(unresolved?.good ?? "");
  const [rejected, setRejected] = useState(unresolved?.rejected ?? "");
  const [pendingId, setPendingId] = useState<string | null>(unresolved?.id ?? null);
  const [status, setStatus] = useState("");
  const [loading, setLoading] = useState(false);
  const [reviewFilter, setReviewFilter] = useState("");
  const [reviewOrder, setReviewOrder] = useState("");
  const [reviewOperation, setReviewOperation] = useState("");
  const [reviewQuantityStatus, setReviewQuantityStatus] = useState("all");
  const hasQuantities = (entry: Entry) =>
    entry.goodQuantity !== null && entry.rejectedQuantity !== null &&
    Number.isSafeInteger(entry.goodQuantity) && Number.isSafeInteger(entry.rejectedQuantity) &&
    entry.goodQuantity >= 0 && entry.rejectedQuantity >= 0;
  const filteredEntries = entries.filter(entry =>
    (reviewQuantityStatus === "all" ||
      (reviewQuantityStatus === "complete" ? hasQuantities(entry) : !hasQuantities(entry))) &&
    (!reviewOrder || entry.productionOrder === reviewOrder) &&
    (!reviewOperation || entry.operation === reviewOperation) &&
    (!reviewFilter || [entry.partNumber, entry.operation, entry.productionOrder, entry.enteredBy]
      .some(value => value.toLocaleLowerCase().includes(reviewFilter.toLocaleLowerCase()))));
  const lastPage = Math.max(0, Math.ceil(filteredEntries.length / 25) - 1);
  const currentPage = Math.min(page, lastPage);
  const visibleEntries = filteredEntries.slice(currentPage * 25, (currentPage + 1) * 25);
  const orders = [...new Set(entries.map(entry => entry.productionOrder))].sort();
  const operations = [...new Set(entries.filter(entry => !reviewOrder || entry.productionOrder === reviewOrder)
    .map(entry => entry.operation))].sort();
  const quantifiedEntries = filteredEntries.filter(hasQuantities);
  const declaredGood = quantifiedEntries.reduce((total, entry) => total + BigInt(entry.goodQuantity!), 0n);
  const declaredRejected = quantifiedEntries.reduce((total, entry) => total + BigInt(entry.rejectedQuantity!), 0n);
  const orderBreakdown = [...new Set(filteredEntries.map(entry => entry.productionOrder))].sort()
    .map(productionOrder => {
      const matching = filteredEntries.filter(entry => entry.productionOrder === productionOrder);
      const quantified = matching.filter(entry => quantifiedEntries.includes(entry));
      return {
        productionOrder, entries: matching.length, quantified: quantified.length,
        good: quantified.reduce((total, entry) => total + BigInt(entry.goodQuantity!), 0n),
        rejected: quantified.reduce((total, entry) => total + BigInt(entry.rejectedQuantity!), 0n)
      };
    });
  const operationBreakdown = [...new Set(filteredEntries.map(entry => entry.operation))].sort()
    .map(operationName => {
      const matching = filteredEntries.filter(entry => entry.operation === operationName);
      const quantified = matching.filter(entry => quantifiedEntries.includes(entry));
      return {
        operationName, entries: matching.length, quantified: quantified.length,
        good: quantified.reduce((total, entry) => total + BigInt(entry.goodQuantity!), 0n),
        rejected: quantified.reduce((total, entry) => total + BigInt(entry.rejectedQuantity!), 0n)
      };
    });
  const url = `/api/supervisor/v1/machines/${encodeURIComponent(scope.machineId)}/entries`;
  const query = new URLSearchParams({ shiftStartsAtUtc: scope.startsAtUtc, shiftEndsAtUtc: scope.endsAtUtc });

  async function refresh(signal?: AbortSignal) {
    const response = await fetch(`${url}?${query}`, signal ? { signal } : {});
    if (!response.ok) throw new Error(`Entry read unavailable (HTTP ${response.status})`);
    const body: unknown = await response.json();
    if (!Array.isArray(body)) throw new Error("Unexpected supervisor entry response");
    const scoped = body.every((item: unknown) => {
      if (!item || typeof item !== "object") return false;
      const entry = item as Partial<Entry>;
      return entry.machineId === scope.machineId &&
        entry.shiftScheduleAssignmentId === scope.shiftScheduleAssignmentId &&
        entry.shiftId === scope.shiftId &&
        entry.shiftStartsAtUtc === scope.startsAtUtc && entry.shiftEndsAtUtc === scope.endsAtUtc &&
        typeof entry.entryId === "string" && typeof entry.productionOrder === "string" &&
        typeof entry.partNumber === "string" && typeof entry.operation === "string" &&
        typeof entry.enteredBy === "string" && typeof entry.recordedAtUtc === "string" &&
        (entry.goodQuantity === null || (typeof entry.goodQuantity === "number" && Number.isSafeInteger(entry.goodQuantity) && entry.goodQuantity >= 0)) &&
        (entry.rejectedQuantity === null || (typeof entry.rejectedQuantity === "number" && Number.isSafeInteger(entry.rejectedQuantity) && entry.rejectedQuantity >= 0));
    });
    if (!scoped) throw new Error("Supervisor entry response contains invalid data or a different shift; review totals withheld");
    setEntries(body as Entry[]);
    setEntriesReadState("ready");
  }
  useEffect(() => {
    const controller = new AbortController();
    setEntries([]); setEntriesReadState("loading"); setStatus("");
    void refresh(controller.signal).catch(error => {
      if (!controller.signal.aborted) { setEntriesReadState("error"); setStatus(String(error)); }
    });
    return () => controller.abort();
  }, [url, scope.startsAtUtc, scope.endsAtUtc]);

  function exportFilteredEntries() {
    // Prefix spreadsheet formulas to prevent execution when a CSV is opened in Excel.
    const cell = (value: string | number | null) => {
      const text = String(value ?? "");
      const safe = /^\s*[=+@-]/.test(text) ? "'" + text : text;
      return '"' + safe.replace(/"/g, '""') + '"';
    };
    const columns = [
      "Entry ID", "Machine ID", "Shift assignment", "Shift", "Shift start UTC",
      "Shift end UTC", "Production order", "Part number", "Operation",
      "Good quantity (declared)", "Rejected quantity (declared)", "Supervisor",
      "Recorded UTC", "Note"
    ];
    const lines = [
      columns.map(cell).join(","),
      ...filteredEntries.map(entry => [
        entry.entryId, entry.machineId, entry.shiftScheduleAssignmentId, entry.shiftId,
        entry.shiftStartsAtUtc, entry.shiftEndsAtUtc, entry.productionOrder,
        entry.partNumber, entry.operation, entry.goodQuantity, entry.rejectedQuantity,
        entry.enteredBy, entry.recordedAtUtc, entry.note
      ].map(cell).join(","))
    ];
    const blob = new Blob(["\uFEFF", lines.join("\r\n")], { type: "text/csv;charset=utf-8" });
    const href = URL.createObjectURL(blob);
    const anchor = document.createElement("a");
    anchor.href = href;
    anchor.download = "supervisor-declarations.csv";
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
    URL.revokeObjectURL(href);
  }

  async function save(event: FormEvent) {
    event.preventDefault();
    if (loading) return;
    if (activeSubmissions.has(scopeKey)) {
      setStatus("The original save is still in progress. Wait for it to finish before retrying."); return;
    }
    if (pendingId && !unresolvedEntries.has(scopeKey)) {
      setPendingId(null); setView("list"); setPage(0);
      setEntriesReadState("loading");
      try { await refresh(); setStatus("The original save was confirmed. Entries refreshed."); }
      catch { setEntriesReadState("error"); setStatus("The original save was confirmed, but the list could not be refreshed."); }
      return;
    }
    if (!/^\d+$/.test(good) || !/^\d+$/.test(rejected) ||
        !Number.isSafeInteger(Number(good)) || !Number.isSafeInteger(Number(rejected))) {
      setStatus("Enter nonnegative whole-number good and rejected quantities."); return;
    }
    setLoading(true); setStatus("");
    // Retain the same ID after an ambiguous network failure; never silently create a second declaration.
    const id = pendingId ?? crypto.randomUUID();
    setPendingId(id);
    unresolvedEntries.set(scopeKey, { id, order, part, operation, note, good, rejected });
    activeSubmissions.add(scopeKey);
    try {
      const response = await fetch(url, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          entryId: id, shiftScheduleAssignmentId: scope.shiftScheduleAssignmentId,
          shiftId: scope.shiftId, shiftStartsAtUtc: scope.startsAtUtc,
          shiftEndsAtUtc: scope.endsAtUtc, productionOrder: order.trim(),
          partNumber: part.trim(), operation: operation.trim(), note: note.trim() || null,
          goodQuantity: Number(good), rejectedQuantity: Number(rejected)
        })
      });
      if (!response.ok) throw new Error(`Save not confirmed (HTTP ${response.status}). Do not submit a new entry until reconciled.`);
      // A successful POST is durable even if the subsequent list refresh fails.
      // Never present a read failure as a failed write or offer a duplicate retry.
      unresolvedEntries.delete(scopeKey);
      setView("list"); setPage(0);
      setPendingId(null); setOrder(""); setPart(""); setOperation(""); setMasterPart(""); setMasterOperations([]); setOperationPage(0); setNote(""); setGood(""); setRejected("");
      try {
        await refresh();
        setStatus("Entry saved to SQL. It is not published as CNC evidence or OEE.");
      } catch {
        setEntriesReadState("error");
        setStatus("Entry saved to SQL, but the saved-entry list could not be refreshed. Use Refresh entries to view it.");
      }
    } catch (error) {
      setStatus(String(error));
    } finally {
      activeSubmissions.delete(scopeKey);
      setLoading(false);
    }
  }
  return <section aria-label="Local supervisor production entry">
    <div hidden={workspaceView !== undefined && workspaceView !== "production"}>
    <h2>{view === "new" ? "New production entry" : "Production entries"}</h2>
    {view === "new" && <>
    <p>Enter production for the selected shift. If saving fails, retry the same entry.</p>
    {pendingId && <p role="alert">An unresolved submission exists for this shift. Retry the same entry to confirm its outcome.</p>}
    <form style={{display:"block",maxWidth:"900px"}} onSubmit={event => { void save(event); }}>
      <fieldset style={{display:"grid",gridTemplateColumns:"repeat(auto-fit,minmax(min(100%,260px),1fr))",gap:"12px",minWidth:0,border:0,padding:0,margin:0}} disabled={loading || Boolean(pendingId)}>
      <label>Production order<input placeholder="e.g. WO-2026-001" required maxLength={200} value={order} onChange={event => { setOrder(event.target.value); setPendingId(null); }} /></label>
      <fieldset style={{gridColumn:"1 / -1",minWidth:0}} disabled={loading || Boolean(pendingId)}>
        <legend>Choose from masters (optional)</legend>
        {partError && <p role="alert">{partError}</p>}
        <label>Master part<select value={masterPart} disabled={partLoading} onChange={e => {
          setMasterPart(e.target.value); setPart(e.target.value); setOperation(""); setMasterOperations([]); setOperationPage(0); setOperationError("");
        }}><option value="">Manual entry</option>
          {masterPart && !masterParts.some(p => p.partNumber === masterPart) && <option value={masterPart}>{masterPart}</option>}
          {masterParts.map(p => <option key={p.partNumber} value={p.partNumber}>{p.partNumber} — {p.displayName}</option>)}
        </select></label>
        <button type="button" disabled={partLoading || partPage === 0} onClick={() => setPartPage(v => v - 1)}>Previous parts</button>
        <button type="button" disabled={partLoading || masterParts.length < 25} onClick={() => setPartPage(v => v + 1)}>Next parts</button>
        {masterPart && <>
          {operationError && <p role="alert">{operationError}</p>}
          <label>Master operation<select disabled={operationLoading} value={operation} onChange={e => setOperation(e.target.value)}>
            <option value="">Select operation</option>
            {operation && !masterOperations.some(o => o.operationCode === operation) && <option value={operation}>{operation}</option>}
            {masterOperations.map(o => <option key={o.operationCode} value={o.operationCode}>{o.operationCode} — {o.displayName}</option>)}
          </select></label>
          <button type="button" disabled={operationLoading || operationPage === 0} onClick={() => setOperationPage(v => v - 1)}>Previous operations</button>
          <button type="button" disabled={operationLoading || masterOperations.length < 25} onClick={() => setOperationPage(v => v + 1)}>Next operations</button>
        </>}
      </fieldset>
      <label>Part number<input placeholder="e.g. GEAR-001" required maxLength={200} value={part} onChange={event => { setPart(event.target.value); setMasterPart(""); setMasterOperations([]); setOperationPage(0); setPendingId(null); }} /></label>
      <label>Operation<input placeholder="e.g. OP-10" required maxLength={200} value={operation} onChange={event => { setOperation(event.target.value); setPendingId(null); }} /></label>
      <label>Good quantity<input placeholder="e.g. 118" required type="number" min="0" step="1" value={good} onChange={event => { setGood(event.target.value); setPendingId(null); }} /></label>
      <label>Rejected quantity<input placeholder="e.g. 2" required type="number" min="0" step="1" value={rejected} onChange={event => { setRejected(event.target.value); setPendingId(null); }} /></label>
      <label style={{gridColumn:"1 / -1"}}>Note<textarea placeholder="e.g. First-piece inspection completed" maxLength={2000} value={note} onChange={event => { setNote(event.target.value); setPendingId(null); }} /></label>
      { /^\d+$/.test(good) && /^\d+$/.test(rejected) && Number.isSafeInteger(Number(good)) && Number.isSafeInteger(Number(rejected)) && <p style={{gridColumn:"1 / -1"}}>Declared total: {(BigInt(good) + BigInt(rejected)).toString()} pieces</p>}
      </fieldset>
      <div style={{display:"flex",flexWrap:"wrap",gap:"8px",marginTop:"16px"}}><button type="submit" disabled={loading}>{loading ? "Saving…" : pendingId ? "Retry same entry" : "Save production entry"}</button>
      <button type="button" disabled={loading || Boolean(pendingId)} onClick={() => { setOrder(""); setPart(""); setOperation(""); setMasterPart(""); setMasterOperations([]); setOperationPage(0); setNote(""); setGood(""); setRejected(""); setStatus(""); setView("list"); }}>Cancel</button></div>
    </form></>}
    {status && <p role="status">{status}</p>}
    {view === "list" && <>
      <div hidden={workspaceView === undefined && reviewSelected}>
      <div style={{display:"flex",flexWrap:"wrap",gap:"8px"}}><button type="button" disabled={loading || entriesReadState !== "ready"} onClick={() => { setStatus(""); setView("new"); }}>New entry</button>
      <button type="button" disabled={loading} onClick={() => { setEntriesReadState("loading"); void refresh().then(() => setStatus("Entries refreshed."), error => { setEntriesReadState("error"); setStatus(String(error)); }); }}>Refresh entries</button></div>
    <h3>Saved entries {entriesReadState === "ready" ? `(${filteredEntries.length} of ${entries.length})` : "(unverified)"}</h3>
    {entriesReadState === "loading" && <p role="status">Loading saved entries for this shift…</p>}
    {entriesReadState === "error" && <p role="alert">Saved-entry history is unavailable. An empty list cannot be interpreted as no production. Refresh entries to retry.</p>}
    {entriesReadState === "ready" && <div style={{display:"grid",gridTemplateColumns:"repeat(auto-fit,minmax(150px,1fr))",gap:"12px",margin:"12px 0"}}>{[["Declared total",declaredGood+declaredRejected],["Declared good",declaredGood],["Declared rejected",declaredRejected]].map(([label,value]) => <section key={String(label)} className="supervisor-detail"><h3>{String(label)}</h3><strong style={{fontSize:"1.6rem"}}>{quantifiedEntries.length ? String(value) : "—"}</strong></section>)}</div>}
    {entriesReadState === "ready" && <p>Filtered declaration totals · {quantifiedEntries.length} of {filteredEntries.length} entries quantified. Not reconciled production or OEE.</p>}
    <section aria-label="Production entry filters" style={{margin:"12px 0"}}>
    <p>Review entries for this exact machine and shift. Filters affect only the display, not saved records or OEE.</p>
    <div style={{display:"grid",gridTemplateColumns:"repeat(auto-fit,minmax(180px,1fr))",gap:"12px",alignItems:"end"}}><label>Filter production order<select value={reviewOrder} onChange={event => { setReviewOrder(event.target.value); setReviewOperation(""); }}>
      <option value="">All production orders</option>
      {orders.map(value => <option key={value} value={value}>{value}</option>)}
    </select></label>
    <label>Filter operation<select value={reviewOperation} onChange={event => setReviewOperation(event.target.value)}>
      <option value="">All operations</option>
      {operations.map(value => <option key={value} value={value}>{value}</option>)}
    </select></label>
    <label>Quantity review<select value={reviewQuantityStatus} onChange={event => setReviewQuantityStatus(event.target.value)}>
      <option value="all">All entries</option>
      <option value="complete">Entries with valid quantities</option>
      <option value="missing">Entries missing or with invalid quantities</option>
    </select></label>
    <label>Search part, operation, order or supervisor<input type="search" value={reviewFilter} onChange={event => setReviewFilter(event.target.value)} /></label></div>
    <div style={{display:"flex",flexWrap:"wrap",gap:"8px",margin:"8px 0"}}><button type="button" disabled={!reviewOrder && !reviewOperation && !reviewFilter && reviewQuantityStatus === "all"} onClick={() => { setReviewOrder(""); setReviewOperation(""); setReviewFilter(""); setReviewQuantityStatus("all"); }}>Clear review filters</button>
    <button type="button" disabled={entriesReadState !== "ready" || filteredEntries.length === 0} onClick={exportFilteredEntries}>Export filtered entries (CSV)</button></div></section>
    <details><summary>Production breakdown</summary>
    {entriesReadState === "ready" && <p aria-label="Filtered supervisor declaration totals">Declared good: {declaredGood.toString()} · Declared rejected: {declaredRejected.toString()} · Quantified entries: {quantifiedEntries.length} of {filteredEntries.length}. These are sums of declarations, not reconciled unique production or OEE.</p>}
    {entriesReadState === "ready" && orderBreakdown.length > 0 && <section aria-label="Declared quantities by production order">
      <h4>Production order breakdown</h4>
      <p>Summed supervisor declarations only. Multiple declarations may refer to overlapping production; these totals are not verified OEE evidence.</p>
      <table>
        <thead><tr><th scope="col">Production order</th><th scope="col">Entries</th><th scope="col">With quantities</th><th scope="col">Declared good</th><th scope="col">Declared rejected</th></tr></thead>
        <tbody>{orderBreakdown.map(item => <tr key={item.productionOrder}>
          <th scope="row">{item.productionOrder}</th><td>{item.entries}</td><td>{item.quantified}</td>
          <td>{item.good.toString()}</td><td>{item.rejected.toString()}</td>
        </tr>)}</tbody>
      </table>
    </section>}
    {entriesReadState === "ready" && operationBreakdown.length > 0 && <section aria-label="Declared quantities by operation">
      <h4>Operation breakdown</h4>
      <p>Totals include only the displayed supervisor declarations. Repeated or overlapping entries are not deduplicated or qualified for OEE.</p>
      <table>
        <thead><tr><th scope="col">Operation</th><th scope="col">Entries</th><th scope="col">With quantities</th><th scope="col">Declared good</th><th scope="col">Declared rejected</th></tr></thead>
        <tbody>{operationBreakdown.map(item => <tr key={item.operationName}>
          <th scope="row">{item.operationName}</th><td>{item.entries}</td><td>{item.quantified}</td>
          <td>{item.good.toString()}</td><td>{item.rejected.toString()}</td>
        </tr>)}</tbody>
      </table>
    </section>}
    </details>

    <details><summary>Advanced production evidence</summary>
    <SupervisorAcceptedIdealTime scope={scope} />
    {entriesReadState === "ready" && entries.length > 0 && <SupervisorDeclaredIdealTime scope={scope} entries={entries} />}
    </details>
    {entriesReadState !== "ready" ? null : entries.length === 0 ? <p>No saved entries returned for this exact shift. This does not prove zero production.</p> :
      filteredEntries.length === 0 ? <p>No saved entries match the review filters. Clear the filters to see all entries for this shift.</p> :
      <div style={{overflowX:"auto"}}><table style={{minWidth:"720px",tableLayout:"fixed"}}><colgroup><col style={{width:"24%"}}/><col style={{width:"18%"}}/><col style={{width:"15%"}}/><col style={{width:"12%"}}/><col style={{width:"13%"}}/><col style={{width:"18%"}}/></colgroup><thead><tr><th scope="col">Production order</th><th scope="col">Part</th><th scope="col">Operation</th><th scope="col">Good</th><th scope="col">Rejected</th><th scope="col">Details</th></tr></thead><tbody>{visibleEntries.map(entry => <tr key={entry.entryId}><td>{entry.productionOrder}</td><td>{entry.partNumber}</td><td>{entry.operation}</td><td>{entry.goodQuantity ?? "Not declared"}</td><td>{entry.rejectedQuantity ?? "Not declared"}</td><td>
        <button type="button" onClick={() => { const panel = document.getElementById("local-declaration-review"); if (panel) { onOpenReviews?.(); panel.dispatchEvent(new window.CustomEvent("open-declaration-review", { detail: entry.entryId })); panel.scrollIntoView?.({ block: "start" }); } }}>Open review</button>
        <details>
          <summary>View details</summary>
          <dl>
            <dt>Entry ID</dt><dd>{entry.entryId}</dd>
            <dt>Machine ID</dt><dd>{entry.machineId}</dd>
            <dt>Shift</dt><dd>{entry.shiftId}</dd>
            <dt>Shift assignment ID</dt><dd>{entry.shiftScheduleAssignmentId}</dd>
            <dt>Shift starts (UTC)</dt><dd>{entry.shiftStartsAtUtc}</dd>
            <dt>Shift ends (UTC)</dt><dd>{entry.shiftEndsAtUtc}</dd>
            <dt>Supervisor</dt><dd>{entry.enteredBy}</dd>
            <dt>Recorded (UTC)</dt><dd>{entry.recordedAtUtc}</dd>
            <dt>Note</dt><dd style={{ whiteSpace: "pre-wrap" }}>{entry.note || "No note recorded"}</dd>
          </dl>
          <p>Saved supervisor declaration only; not an approved or reconciled production fact.</p>
          <SupervisorEntryReadiness machineId={scope.machineId} entryId={entry.entryId} />
          <SupervisorProductionAuthority machineId={scope.machineId} entryId={entry.entryId} />
        </details>
      </td></tr>)}</tbody></table></div>}
    {entriesReadState === "ready" && filteredEntries.length > 0 && <nav aria-label="Production entry pages">
      <button type="button" disabled={currentPage === 0} onClick={() => setPage(currentPage - 1)}>Previous entries</button>
      <span>Page {currentPage + 1} of {lastPage + 1}</span>
      <button type="button" disabled={currentPage === lastPage} onClick={() => setPage(currentPage + 1)}>Next entries</button>
    </nav>}
    </div>
    </>}
    </div>
    <div hidden={workspaceView !== undefined && workspaceView !== "reviews"}>
    {workspaceView === "reviews" && <><h2>Reviews &amp; Corrections</h2><p>Production declarations and corrections for the selected shift.</p></>}
    {entriesReadState === "ready" && (workspaceView !== undefined || view === "list") && <SupervisorLocalReviewPanel scope={scope} entries={entries} onSelectionChange={setReviewSelected} />}
    {workspaceView === "reviews" && entriesReadState !== "ready" && <p role="status">Production declarations {entriesReadState === "loading" ? "loading" : "unavailable"}. Refresh entries in Production entry.</p>}
    </div>
  </section>;
}
