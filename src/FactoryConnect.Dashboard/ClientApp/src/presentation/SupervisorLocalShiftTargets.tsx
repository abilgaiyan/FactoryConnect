import { useEffect, useState, type FormEvent } from "react";

type Scope = {
  machineId: string; shiftScheduleAssignmentId: string; shiftId: string;
  startsAtUtc: string; endsAtUtc: string;
};
type Revision = {
  targetRevisionId: string; machineId: string; shiftScheduleAssignmentId: string;
  shiftId: string; shiftStartsAtUtc: string; shiftEndsAtUtc: string;
  revisionNumber: number; targetQuantity: number; quantityUnit: string;
  productionOrder: string | null; partNumber: string | null;
  operation: string | null; revisionReason: string | null;
  enteredBy: string; recordedAtUtc: string;
};

export function buildShiftTargetHistoryCsv(scope: Scope, revisions: readonly Revision[]): string {
  const cell = (value: string | number) => {
    const text = String(value);
    const safe = /^\s*[=+@-]/.test(text) ? "'" + text : text;
    return '"' + safe.replace(/"/g, '""') + '"';
  };
  const columns = ["Machine ID", "Shift assignment", "Shift ID", "Shift start UTC", "Shift end UTC",
    "Revision", "Target quantity", "Unit", "Production order", "Part number", "Operation",
    "Revision reason", "Entered by", "Recorded UTC", "Evidence classification"];
  const rows = revisions.map(item => [
    scope.machineId, scope.shiftScheduleAssignmentId, scope.shiftId, scope.startsAtUtc, scope.endsAtUtc,
    item.revisionNumber, item.targetQuantity, item.quantityUnit, item.productionOrder ?? "",
    item.partNumber ?? "", item.operation ?? "", item.revisionReason ?? "",
    item.enteredBy, item.recordedAtUtc, "Planning target only; not achieved production or OEE evidence"
  ]);
  return [columns, ...rows].map(row => row.map(cell).join(",")).join("\r\n");
}

export function SupervisorLocalShiftTargets({ scope, summaryOnly = false, historyOnly = false }: { readonly scope: Scope; readonly summaryOnly?: boolean; readonly historyOnly?: boolean }) {
  const [view, setView] = useState<"list" | "form">("list");
  const [page, setPage] = useState(0);
  const [history, setHistory] = useState<Revision[]>([]);
  const [quantity, setQuantity] = useState("");
  const [unit, setUnit] = useState("pieces");
  const [order, setOrder] = useState("");
  const [part, setPart] = useState("");
  const [operation, setOperation] = useState("");
  const [reason, setReason] = useState("");
  const [pendingId, setPendingId] = useState<string | null>(null);
  const [pendingPayload, setPendingPayload] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [loading, setLoading] = useState(true);
  const [status, setStatus] = useState("");
  const [loadError, setLoadError] = useState("");
  const [refreshKey, setRefreshKey] = useState(0);
  const url = `/api/supervisor/v1/machines/${encodeURIComponent(scope.machineId)}/shift-targets`;
  const query = new URLSearchParams({
    assignmentId: scope.shiftScheduleAssignmentId,
    shiftStartsAtUtc: scope.startsAtUtc,
    shiftEndsAtUtc: scope.endsAtUtc
  });
  useEffect(() => {
    const controller = new AbortController();
    setHistory([]); setLoadError(""); setLoading(true);
    void fetch(`${url}?${query}`, { signal: controller.signal }).then(async response => {
      if (!response.ok) throw new Error(`Shift targets unavailable (HTTP ${response.status})`);
      const body: unknown = await response.json();
      if (!Array.isArray(body)) throw new Error("Unexpected shift target history");
      if (!controller.signal.aborted) {
        setHistory(body as Revision[]);
        if (pendingId && body.some((item: Revision) => item.targetRevisionId === pendingId)) {
          setPendingId(null); setPendingPayload(null); setView("list");
          setQuantity(""); setReason("");
          setStatus("Previously uncertain save confirmed in SQL revision history.");
        }
      }
    }).catch(error => {
      if (!controller.signal.aborted) setLoadError(String(error));
    }).finally(() => { if (!controller.signal.aborted) setLoading(false); });
    return () => controller.abort();
  }, [url, scope.shiftScheduleAssignmentId, scope.startsAtUtc, scope.endsAtUtc, refreshKey]);

  function exportHistory() {
    if (loading || loadError || !history.length) return;
    const csv = buildShiftTargetHistoryCsv(scope, history);
    const href = URL.createObjectURL(new Blob(["\uFEFF", csv], { type: "text/csv;charset=utf-8" }));
    const anchor = document.createElement("a");
    anchor.href = href;
    anchor.download = "supervisor-shift-target-history.csv";
    document.body.appendChild(anchor);
    anchor.click(); anchor.remove();
    URL.revokeObjectURL(href);
  }

  // Revision authority is the highest SQL revision number, not response array order.
  // Use the same head for the visible plan and optimistic-concurrency writes.
  const head = history.reduce<Revision | null>((latest, item) =>
    !latest || item.revisionNumber > latest.revisionNumber ? item : latest, null);
  const current = head;
  const lastPage = Math.max(0, Math.ceil(history.length / 25) - 1);
  const currentPage = Math.min(page, lastPage);
  const previous = current
    ? history.filter(item => item.revisionNumber < current.revisionNumber)
      .reduce<Revision | null>((latest, item) =>
        !latest || item.revisionNumber > latest.revisionNumber ? item : latest, null)
    : null;
  const comparableTargets = Boolean(current && previous &&
    current.quantityUnit.trim().toLocaleLowerCase() === previous.quantityUnit.trim().toLocaleLowerCase() &&
    current.productionOrder === previous.productionOrder &&
    current.partNumber === previous.partNumber &&
    current.operation === previous.operation);
  function copyCurrentIntoRevision() {
    if (!current || loading || loadError || saving || pendingId) return;
    setView("form");
    setQuantity(String(current.targetQuantity));
    setUnit(current.quantityUnit);
    setOrder(current.productionOrder ?? "");
    setPart(current.partNumber ?? "");
    setOperation(current.operation ?? "");
    setReason("");
    setStatus("Current target copied into revision form. Enter a revision reason and save to create a new revision.");
  }
  async function save(event: FormEvent) {
    event.preventDefault();
    if (historyOnly || saving || loading || loadError) return;
    if (!/^(?:0|[1-9]\d*)(?:\.\d{1,3})?$/.test(quantity) ||
        !Number.isFinite(Number(quantity)) || Number(quantity) >= 1e15) {
      setStatus("Enter a nonnegative target with at most three decimal places."); return;
    }
    if (!pendingPayload && (!unit.trim() || (head && !reason.trim()))) {
      setStatus("Provide a unit and a reason for every revision."); return;
    }
    const id = pendingId ?? crypto.randomUUID();
    const payload = pendingPayload ?? JSON.stringify({
      targetRevisionId: id, shiftScheduleAssignmentId: scope.shiftScheduleAssignmentId,
      shiftId: scope.shiftId, shiftStartsAtUtc: scope.startsAtUtc,
      shiftEndsAtUtc: scope.endsAtUtc, revisionNumber: (head?.revisionNumber ?? 0) + 1,
      expectedHeadRevisionId: head?.targetRevisionId ?? null,
      targetQuantity: Number(quantity), quantityUnit: unit.trim(),
      productionOrder: order.trim() || null, partNumber: part.trim() || null,
      operation: operation.trim() || null, revisionReason: reason.trim() || null
    });
    setPendingId(id); setPendingPayload(payload); setSaving(true); setStatus("");
    try {
      const response = await fetch(url, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: payload
      });
      if (!response.ok) throw new Error(`Save not confirmed (HTTP ${response.status}). Check history before retrying.`);
      setPendingId(null); setPendingPayload(null); setView("list"); setQuantity(""); setReason("");
      setStatus("Shift target revision saved. This is planning only, not accepted production or OEE evidence.");
      setRefreshKey(value => value + 1);
    } catch (error) {
      setStatus(String(error));
    } finally {
      setSaving(false);
    }
  }
  if (summaryOnly) return <section aria-label="Current shift planning target" className="supervisor-detail">
    <h3>Current whole-shift target · SQL planning</h3>
    <button type="button" disabled={loading} onClick={() => setRefreshKey(value => value + 1)}>Refresh current SQL target</button>
    <p>Refresh after editing a target to retrieve the latest saved revision. This read is independent of the OEE report.</p>
    {loading ? <p>Loading target…</p> : loadError ? <p role="alert">{loadError}</p> : current ? <>
      <p><strong>{current.targetQuantity} {current.quantityUnit}</strong> · Revision {current.revisionNumber}</p>
      <p>Order {current.productionOrder || "—"} · Part {current.partNumber || "—"} · Operation {current.operation || "—"}</p>
      <p>Planning only: verified actual production and target attainment are not established.</p>
    </> : <p>No shift target has been entered. Actual production is not inferred as zero.</p>}
  </section>;
  return <section aria-label="Durable shift planning targets" className="supervisor-editor">
    <h2>{historyOnly ? "Shift target history" : "Shift targets · SQL planning history"}</h2>
    <p>Exact machine and shift occurrence: {scope.shiftId} · {scope.startsAtUtc} – {scope.endsAtUtc} UTC.</p>
    <p>Targets are whole-shift goals. Revisions replace the previous goal; they are never added together or treated as achieved production.</p>
    <button type="button" onClick={() => setRefreshKey(value => value + 1)}>Reload target history</button>
    {loadError && <p role="alert">{loadError}. Saving is disabled until a successful read.</p>}
    {view === "list" && <>
    <h3>Current whole-shift target</h3>
    {loading ? <p>Loading current target…</p> : loadError ? <p>Current target unavailable until SQL history loads.</p> : current ?
      <section aria-label="Current shift planning target" className="supervisor-detail">
        <p><strong>{current.targetQuantity} {current.quantityUnit}</strong> · Revision {current.revisionNumber}</p>
        <p>Order {current.productionOrder || "—"} · Part {current.partNumber || "—"} · Operation {current.operation || "—"}</p>
        <p>Updated {current.recordedAtUtc} by {current.enteredBy}</p>
        {previous && <p aria-label="Target revision comparison">
          {comparableTargets
            ? `Change from revision ${previous.revisionNumber}: ${current.targetQuantity - previous.targetQuantity >= 0 ? "+" : ""}${Number((current.targetQuantity - previous.targetQuantity).toFixed(3))} ${current.quantityUnit} (planning target change only)`
            : `Revision ${previous.revisionNumber} used a different unit or production context; numeric target change is not comparable.`}
        </p>}
        <p>Planning goal only — no actual achieved quantity or target attainment is established.</p>
      </section> : <p>No shift target has been entered.</p>}
    {!historyOnly && <button type="button" disabled={loading || Boolean(loadError) || saving || Boolean(pendingId)} onClick={() => { if (current) copyCurrentIntoRevision(); else { setQuantity(""); setUnit("pieces"); setOrder(""); setPart(""); setOperation(""); setReason(""); setStatus(""); setView("form"); } }}>{current ? "Revise target" : "New target"}</button>}
    <h3>Revision history</h3>
    <button type="button" disabled={loading || Boolean(loadError) || !history.length} onClick={exportHistory}>Export target history (CSV)</button>
    <p>CSV exports planning revisions only, not achieved production or qualified OEE.</p>
    {loading && <p>Loading SQL target history…</p>}
    {!loading && !loadError && !history.length && <p>Target not provided · TargetMissing</p>}
    {history.length > 0 && <><div style={{overflowX:"auto"}}><table aria-label="Shift target revision history"><thead><tr><th>Revision</th><th>Target quantity</th><th>Unit</th><th>Production order</th><th>Part</th><th>Operation</th><th>Status</th><th>Revision details</th></tr></thead><tbody>{history.slice(currentPage*25,(currentPage+1)*25).map(item => <tr key={item.targetRevisionId}><td>Revision {item.revisionNumber}</td><td>{item.targetQuantity}</td><td>{item.quantityUnit}</td><td>{item.productionOrder || "—"}</td><td>{item.partNumber || "—"}</td><td>{item.operation || "—"}</td><td>{item.targetRevisionId === current?.targetRevisionId ? "Current" : "Previous"}</td><td><details><summary>Details</summary><div style={{overflowWrap:"anywhere"}}><p>Entered by: {item.enteredBy}</p><p>Recorded UTC: {item.recordedAtUtc}</p><p>Reason: {item.revisionReason || "Initial target"}</p></div></details></td></tr>)}</tbody></table></div><nav aria-label="Target history pages"><button type="button" disabled={currentPage===0} onClick={()=>setPage(currentPage-1)}>Previous targets</button> Page {currentPage+1} of {lastPage+1} <button type="button" disabled={currentPage===lastPage} onClick={()=>setPage(currentPage+1)}>Next targets</button></nav></>}
    </>}
    {!historyOnly && <div hidden={view !== "form"}>
    <form style={{display:"block",maxWidth:"900px"}} onSubmit={save}>
      <fieldset style={{display:"grid",gridTemplateColumns:"repeat(auto-fit,minmax(min(100%,240px),1fr))",gap:"12px",minWidth:0}} disabled={saving || loading || Boolean(loadError)}>
        <legend>{head ? "Revise whole-shift target" : "Set first whole-shift target"}</legend>
        {current && <button type="button" disabled={Boolean(pendingId)} onClick={copyCurrentIntoRevision}>Copy current target to revision form</button>}
        <label>Target quantity<input required inputMode="decimal" disabled={Boolean(pendingId)} value={quantity} onChange={event => setQuantity(event.target.value)} /></label>
        <label>Unit<input required maxLength={50} disabled={Boolean(pendingId)} value={unit} onChange={event => setUnit(event.target.value)} /></label>
        <label>Production order<input maxLength={200} disabled={Boolean(pendingId)} value={order} onChange={event => setOrder(event.target.value)} /></label>
        <label>Part number<input maxLength={200} disabled={Boolean(pendingId)} value={part} onChange={event => setPart(event.target.value)} /></label>
        <label>Operation<input maxLength={200} disabled={Boolean(pendingId)} value={operation} onChange={event => setOperation(event.target.value)} /></label>
        <label style={{gridColumn:"1 / -1"}}>Revision reason {head ? "(required)" : "(optional)"}<textarea required={Boolean(head)} maxLength={2000} disabled={Boolean(pendingId)} value={reason} onChange={event => setReason(event.target.value)} /></label>
        <div style={{gridColumn:"1 / -1",display:"flex",gap:"8px"}}><button type="submit">Save target revision</button><button type="button" disabled={Boolean(pendingId)} onClick={()=>{setView("list");setStatus("");}}>Cancel</button></div>
      </fieldset>
    </form>
    </div>}
    {pendingId && <p role="alert">Save outcome is uncertain. Reload history to reconcile, or retry with the same revision ID; do not create another revision.</p>}
    {status && <p role="status">{status}</p>}
    <p>Actual achieved: not established. No target approval, sealed baseline, target achievement, or OEE Performance qualification is implied.</p>
  </section>;
}
