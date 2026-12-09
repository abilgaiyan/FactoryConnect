import { useEffect, useMemo, useState } from "react";
import { SupervisorLocalRevisionPanel } from "./SupervisorLocalRevisionPanel";

type Scope = { machineId: string; startsAtUtc: string; endsAtUtc: string };
type Declaration = { entryId: string; productionOrder: string; partNumber: string; operation: string; enteredBy: string; goodQuantity: number | null; rejectedQuantity: number | null };
type Review = { entryId: string; decisionId: string | null; decision: "Pending" | "Approved" | "Rejected"; reason: string | null; reviewedBy: string | null; reviewedAtUtc: string | null };
type Pending = { entryId: string; decisionId: string; decision: "Approved" | "Rejected"; reason: string };

// Mount on first expansion, then retain the panel so closing it does not discard
// an in-flight correction or the identity of an uncertain submission.
function LazyCorrectionHistory(props: Parameters<typeof SupervisorLocalRevisionPanel>[0]) {
  const [activated, setActivated] = useState(false);
  return <details onToggle={event => { if (event.currentTarget.open) setActivated(true); }}>
    <summary>Corrections and revision history</summary>
    {activated && <SupervisorLocalRevisionPanel {...props} />}
  </details>;
}

export function SupervisorLocalReviewPanel({ scope, entries, onSelectionChange }: { readonly scope: Scope; readonly entries: readonly Declaration[]; readonly onSelectionChange?: (selected: boolean) => void }) {
  const [reviews, setReviews] = useState<Review[]>([]);
  const [reviewReadState, setReviewReadState] = useState<"loading" | "ready" | "error">("loading");
  const [status, setStatus] = useState("");
  const [reason, setReason] = useState("");
  const [selected, setSelected] = useState("");
  useEffect(() => { onSelectionChange?.(Boolean(selected)); }, [selected, onSelectionChange]);
  const [page, setPage] = useState(0);
  const [pending, setPending] = useState<Pending | null>(null);
  const [busy, setBusy] = useState(false);
  const [decisionFilter, setDecisionFilter] = useState<"All" | "Pending" | "Approved" | "Rejected">("All");
  useEffect(() => {
    function openEntry(event: Event) {
      const id = (event as CustomEvent<string>).detail;
      if (!busy && !pending && reviewReadState === "ready" && entries.some(entry => entry.entryId === id)) {
        setSelected(id); setReason("");
      }
    }
    const panel = document.getElementById("local-declaration-review");
    panel?.addEventListener("open-declaration-review", openEntry);
    return () => panel?.removeEventListener("open-declaration-review", openEntry);
  }, [entries, busy, pending, reviewReadState]);
  const base = `/api/supervisor/v1/machines/${encodeURIComponent(scope.machineId)}`;
  const query = new URLSearchParams({ shiftStartsAtUtc: scope.startsAtUtc, shiftEndsAtUtc: scope.endsAtUtc });

  async function refresh(signal?: AbortSignal) {
    const response = await fetch(`${base}/reviews?${query}`, signal ? { signal } : {});
    if (!response.ok) throw new Error(`Review read unavailable (HTTP ${response.status})`);
    const data: unknown = await response.json();
    if (!Array.isArray(data)) throw new Error("Invalid review response");
    const loaded = data as Review[];
    setReviews(loaded);
    setReviewReadState("ready");
    return loaded;
  }

  useEffect(() => {
    const controller = new AbortController();
    setReviews([]); setReviewReadState("loading"); setStatus(""); setSelected(""); setReason(""); setPending(null);
    void refresh(controller.signal).catch(error => {
      if (!controller.signal.aborted) { setReviewReadState("error"); setStatus(String(error)); }
    });
    return () => controller.abort();
  }, [base, scope.startsAtUtc, scope.endsAtUtc]);

  const byEntry = useMemo(() => new Map(reviews.map(review => [review.entryId, review])), [reviews]);
  const { pendingCount, approvedCount, rejectedCount } = useMemo(() => {
    let pendingCount = 0, approvedCount = 0, rejectedCount = 0;
    for (const entry of entries) {
      const decision = byEntry.get(entry.entryId)?.decision ?? "Pending";
      if (decision === "Pending") pendingCount++;
      else if (decision === "Approved") approvedCount++;
      else if (decision === "Rejected") rejectedCount++;
    }
    return { pendingCount, approvedCount, rejectedCount };
  }, [entries, byEntry]);
  const visibleEntries = useMemo(() => entries.filter(entry => decisionFilter === "All" || (byEntry.get(entry.entryId)?.decision ?? "Pending") === decisionFilter), [entries, byEntry, decisionFilter]);

  const lastPage = Math.max(0, Math.ceil(visibleEntries.length / 25) - 1);
  const currentPage = Math.min(page, lastPage);
  const displayedEntries = selected ? entries.filter(entry => entry.entryId === selected) : visibleEntries.slice(currentPage * 25, (currentPage + 1) * 25);

  async function decide(entryId: string, decision: "Approved" | "Rejected") {
    if (busy || reviewReadState !== "ready") return;
    const trimmed = reason.trim();
    if (!trimmed) { setStatus("A review reason is required."); return; }
    if (pending && (pending.entryId !== entryId || pending.decision !== decision || pending.reason !== trimmed)) {
      setStatus("A previous decision may have been saved. Refresh reviews to reconcile before changing it.");
      return;
    }
    const attempt = pending ?? { entryId, decision, reason: trimmed, decisionId: crypto.randomUUID() };
    setPending(attempt); setBusy(true); setStatus("");
    try {
      const response = await fetch(`${base}/entries/${encodeURIComponent(entryId)}/review`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ decisionId: attempt.decisionId, decision: attempt.decision, reason: attempt.reason })
      });
      if (!response.ok) throw new Error(`Decision not confirmed (HTTP ${response.status}). Refresh before changing the decision.`);
      setPending(null); setReason(""); setSelected("");
      try { await refresh(); setStatus("Local review decision saved. No production quantity or OEE was published."); }
      catch { setReviewReadState("error"); setStatus("Decision saved, but review refresh failed. Use Refresh reviews."); }
    } catch (error) { setStatus(String(error)); }
    finally { setBusy(false); }
  }

  return <section id="local-declaration-review" aria-label="Local declaration review">
    <h3>{selected ? "Review production entry" : "Declaration review"} · local commissioning only</h3>
    {reviewReadState === "ready" ? <p>Pending: {pendingCount} · Approved: {approvedCount} · Rejected: {rejectedCount}. Decisions are immutable local review records, not authenticated factory approvals or qualified OEE evidence.</p> : <p role={reviewReadState === "error" ? "alert" : "status"}>Review decisions {reviewReadState === "error" ? "unavailable" : "loading"}; approval status cannot be inferred as Pending. Refresh reviews to retry.</p>}
    <button type="button" disabled={busy} onClick={() => {
      setReviewReadState("loading");
      void refresh().then(loaded => {
        const confirmed = pending && loaded.find(review => review.entryId === pending.entryId && review.decisionId === pending.decisionId && review.decision === pending.decision && review.reason === pending.reason);
        if (confirmed) {
          setPending(null); setSelected(""); setReason("");
          setStatus("Original review decision confirmed. No production quantity or OEE was published.");
        } else { setStatus("Review decisions refreshed."); }
      }, error => { setReviewReadState("error"); setStatus(String(error)); });
    }}>Refresh reviews</button>
    {status && <p role="status">{status}</p>}
    {reviewReadState === "ready" && <>{!selected && <><label>Filter review decisions<select aria-label="Filter review decisions" value={decisionFilter} onChange={event => { setDecisionFilter(event.target.value as typeof decisionFilter); setPage(0); }}>
      <option value="All">All decisions</option><option value="Pending">Pending</option><option value="Approved">Approved locally</option><option value="Rejected">Rejected locally</option>
    </select></label>
    <p role="status">Showing {visibleEntries.length} of {entries.length} declarations. Review status is local commissioning evidence only, not qualified OEE.</p>
    {visibleEntries.length === 0 && <p>No declarations match the selected review decision.</p>}
    </>}
    <div style={{overflowX:"auto"}}><table aria-label="Production declaration reviews"><thead><tr>{["Production order","Part number","Operation","Good","Rejected","Total","Status","Actions / review details"].map(label => <th key={label} scope="col">{label}</th>)}</tr></thead><tbody>{displayedEntries.map(entry => {
      const review = byEntry.get(entry.entryId);
      const decision = review?.decision ?? "Pending";
      return <tr key={entry.entryId}>
        <td>{entry.productionOrder}</td><td>{entry.partNumber}</td><td>{entry.operation}</td>
        <td>{entry.goodQuantity ?? "Missing"}</td><td>{entry.rejectedQuantity ?? "Missing"}</td><td>{entry.goodQuantity === null || entry.rejectedQuantity === null || !Number.isSafeInteger(entry.goodQuantity + entry.rejectedQuantity) ? "Missing" : entry.goodQuantity + entry.rejectedQuantity}</td><td>{decision}</td>
        <td><details><summary>Declaration author</summary><p>{entry.enteredBy}</p></details>
        {review?.decisionId ? <details><summary>Review details</summary><p>Reviewer: {review.reviewedBy} · UTC: {review.reviewedAtUtc} · Reason: {review.reason} · Decision ID: {review.decisionId}</p></details> :
          selected === entry.entryId ? <div>
            <label>Review reason<textarea required maxLength={2000} value={reason} disabled={busy || pending !== null} onChange={event => setReason(event.target.value)} /></label>
            <button type="button" disabled={busy || !reason.trim() || (pending !== null && (pending.entryId !== entry.entryId || pending.decision !== "Approved"))} onClick={() => { void decide(entry.entryId, "Approved"); }}>Approve locally</button>
            <button type="button" disabled={busy || !reason.trim() || (pending !== null && (pending.entryId !== entry.entryId || pending.decision !== "Rejected"))} onClick={() => { void decide(entry.entryId, "Rejected"); }}>Reject locally</button>
            <button type="button" disabled={busy || pending !== null} onClick={() => { setSelected(""); setReason(""); }}>Cancel</button>
          </div> : <button type="button" disabled={busy || pending !== null} onClick={() => { setSelected(entry.entryId); setReason(""); }}>Review entry</button>}
        <LazyCorrectionHistory key={JSON.stringify([scope.machineId, scope.startsAtUtc, scope.endsAtUtc, entry.entryId])} machineId={scope.machineId} entry={entry} startsAtUtc={scope.startsAtUtc} endsAtUtc={scope.endsAtUtc} />
      </td></tr>;
    })}</tbody></table></div>
    {!selected && <nav aria-label="Review pagination"><button type="button" disabled={currentPage === 0 || busy} onClick={() => setPage(currentPage - 1)}>Previous reviews</button><span>Page {currentPage + 1} of {lastPage + 1}</span><button type="button" disabled={currentPage >= lastPage || busy} onClick={() => setPage(currentPage + 1)}>Next reviews</button></nav>}
    {selected && byEntry.get(selected)?.decisionId && <button type="button" disabled={busy || pending !== null} onClick={() => { setSelected(""); setReason(""); }}>Return to reviews</button>}
    </>}
  </section>;
}
