import { useEffect, useState } from "react";

type Entry = { entryId: string; productionOrder: string; partNumber: string; operation: string; goodQuantity: number | null; rejectedQuantity: number | null };
type RevisionReview = { revisionId: string; decisionId: string | null; decision: "Pending" | "Approved" | "Rejected"; reason: string | null; reviewedBy: string | null; reviewedAtUtc: string | null };
type Revision = { revisionId: string; revisionNumber: number; productionOrder: string; partNumber: string; operation: string; note: string | null; goodQuantity: number | null; rejectedQuantity: number | null; correctionReason: string; revisedBy: string; revisedAtUtc: string };

export function SupervisorLocalRevisionPanel({ machineId, entry, startsAtUtc, endsAtUtc }: { readonly machineId: string; readonly entry: Entry; readonly startsAtUtc: string; readonly endsAtUtc: string }) {
  const [history, setHistory] = useState<Revision[]>([]);
  const [reviews, setReviews] = useState<RevisionReview[]>([]);
  const [readState, setReadState] = useState<"loading" | "ready" | "error">("loading");
  const [reviewReason, setReviewReason] = useState("");
  const [reviewTarget, setReviewTarget] = useState("");
  const [pendingReview, setPendingReview] = useState<{ revisionId: string; decisionId: string; decision: "Approved" | "Rejected"; reason: string } | null>(null);
  const [status, setStatus] = useState("");
  const [editing, setEditing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [order, setOrder] = useState(entry.productionOrder);
  const [part, setPart] = useState(entry.partNumber);
  const [operation, setOperation] = useState(entry.operation);
  const [note, setNote] = useState("");
  const [good, setGood] = useState(entry.goodQuantity?.toString() ?? "");
  const [rejected, setRejected] = useState(entry.rejectedQuantity?.toString() ?? "");
  const [reason, setReason] = useState("");
  const [retry, setRetry] = useState<(Omit<Revision, "revisedBy" | "revisedAtUtc"> & { expectedRevisionId: string | null }) | null>(null);
  const [page, setPage] = useState(0);
  const url = `/api/supervisor/v1/machines/${encodeURIComponent(machineId)}/entries/${encodeURIComponent(entry.entryId)}/revisions`;

  async function refresh(signal?: AbortSignal) {
    const response = await fetch(url, signal ? { signal } : {});
    if (!response.ok) throw new Error(`Revision history unavailable (HTTP ${response.status})`);
    const value: unknown = await response.json();
    if (!Array.isArray(value)) throw new Error("Invalid revision history");
    setHistory(value as Revision[]);
    const query = new URLSearchParams({ shiftStartsAtUtc: startsAtUtc, shiftEndsAtUtc: endsAtUtc, entryId: entry.entryId });
    const reviewResponse = await fetch(`/api/supervisor/v1/machines/${encodeURIComponent(machineId)}/revision-reviews?${query}`, signal ? { signal } : {});
    if (!reviewResponse.ok) throw new Error(`Revision review history unavailable (HTTP ${reviewResponse.status})`);
    const reviewBody: unknown = await reviewResponse.json();
    if (!Array.isArray(reviewBody)) throw new Error("Invalid revision review history");
    setReviews(reviewBody as RevisionReview[]);
    setReadState("ready");
    return { revisions: value as Revision[], reviews: reviewBody as RevisionReview[] };
  }

  useEffect(() => {
    const controller = new AbortController();
    setHistory([]); setReviews([]); setReadState("loading"); setEditing(false); setStatus(""); setRetry(null); setPendingReview(null); setReviewTarget(""); setReviewReason("");
    void refresh(controller.signal).catch(error => { if (!controller.signal.aborted) { setReadState("error"); setStatus(String(error)); } });
    return () => controller.abort();
  }, [url, startsAtUtc, endsAtUtc]);

  const head = history.at(-1);
  const lastPage = Math.max(0, Math.ceil(history.length / 25) - 1);
  const currentPage = Math.min(page, lastPage);
  const reviewById = new Map(reviews.map(review => [review.revisionId, review]));
  async function decide(revisionId: string, decision: "Approved" | "Rejected") {
    if (busy || readState !== "ready" || !reviewReason.trim()) return;
    if (pendingReview && (pendingReview.revisionId !== revisionId || pendingReview.decision !== decision || pendingReview.reason !== reviewReason.trim())) return;
    const attempt = pendingReview ?? { revisionId, decisionId: crypto.randomUUID(), decision, reason: reviewReason.trim() };
    setPendingReview(attempt); setBusy(true); setStatus("");
    try {
      const response = await fetch(`/api/supervisor/v1/machines/${encodeURIComponent(machineId)}/revisions/${encodeURIComponent(revisionId)}/review`, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ decisionId: attempt.decisionId, decision: attempt.decision, reason: attempt.reason })
      });
      if (!response.ok) throw new Error(`Review not confirmed (HTTP ${response.status}). Refresh before retrying.`);
      setPendingReview(null); setReviewTarget(""); setReviewReason("");
      try { await refresh(); setStatus("Revision review saved. No OEE evidence published."); }
      catch { setReadState("error"); setStatus("Revision review saved, but history refresh failed. Refresh corrections."); }
    } catch (error) { setStatus(String(error)); }
    finally { setBusy(false); }
  }
  function begin() {
    setOrder(head?.productionOrder ?? entry.productionOrder);
    setPart(head?.partNumber ?? entry.partNumber);
    setOperation(head?.operation ?? entry.operation);
    setNote(head?.note ?? "");
    setGood((head ? head.goodQuantity : entry.goodQuantity)?.toString() ?? "");
    setRejected((head ? head.rejectedQuantity : entry.rejectedQuantity)?.toString() ?? "");
    setReason(""); setRetry(null); setEditing(true);
  }

  async function submit() {
    if (busy || readState !== "ready") return;
    if (!order.trim() || !part.trim() || !operation.trim() || !reason.trim()) {
      setStatus("Production details and correction reason are required."); return;
    }
    if ((good === "") !== (rejected === "") || (good !== "" && (!/^\d+$/.test(good) || !/^\d+$/.test(rejected) || !Number.isSafeInteger(Number(good)) || !Number.isSafeInteger(Number(rejected))))) {
      setStatus("Enter both nonnegative quantities or leave both blank."); return;
    }
    const attempt = retry ?? { revisionId: crypto.randomUUID(), expectedRevisionId: head?.revisionId ?? null,
          revisionNumber: (head?.revisionNumber ?? 0) + 1, productionOrder: order.trim(),
          partNumber: part.trim(), operation: operation.trim(), note: note || null,
          goodQuantity: good === "" ? null : Number(good), rejectedQuantity: rejected === "" ? null : Number(rejected),
          correctionReason: reason.trim() };
    setRetry(attempt); setBusy(true); setStatus("");
    try {
      const response = await fetch(url, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(attempt) });
      if (!response.ok) throw new Error(`Correction not confirmed (HTTP ${response.status}). Refresh history before changing values.`);
      setRetry(null); setEditing(false);
      try { await refresh(); setStatus("Correction recorded as a new unreviewed revision. No OEE evidence published."); }
      catch { setReadState("error"); setStatus("Correction saved, but history refresh failed. Refresh corrections."); }
    } catch (error) { setStatus(String(error)); }
    finally { setBusy(false); }
  }

  return <div aria-label="Declaration correction history">
    {readState !== "ready" && <p role={readState === "error" ? "alert" : "status"}>Correction and review history {readState === "error" ? "unavailable" : "loading"}. No Pending or Approved status is inferred until both reads succeed.</p>}
    {readState === "ready" && <p>Corrections: {history.length}. Original review decisions apply only to the original declaration, never to corrections. Corrections require their own independent review.</p>}
    <button type="button" disabled={busy || readState === "loading"} onClick={() => { setReadState("loading"); void refresh().then(loaded => {
      const match = retry && loaded.revisions.find(item => item.revisionId === retry.revisionId && item.revisionNumber === retry.revisionNumber && item.productionOrder === retry.productionOrder && item.partNumber === retry.partNumber && item.operation === retry.operation && item.note === retry.note && item.goodQuantity === retry.goodQuantity && item.rejectedQuantity === retry.rejectedQuantity && item.correctionReason === retry.correctionReason);
      if (match) { setRetry(null); setEditing(false); setStatus("Original correction confirmed. No OEE evidence published."); }
      else if (pendingReview && loaded.reviews.some(item => item.revisionId === pendingReview.revisionId && item.decisionId === pendingReview.decisionId && item.decision === pendingReview.decision && item.reason === pendingReview.reason)) {
        setPendingReview(null); setReviewTarget(""); setReviewReason(""); setStatus("Original correction review confirmed. No OEE evidence published.");
      } else if (pendingReview) { setStatus("Correction review remains unconfirmed. Retry the original decision if available."); }
      else { setStatus(retry ? "Correction remains unconfirmed. Retry the original payload." : "Revision history refreshed."); }
    }, error => { setReadState("error"); setStatus(String(error)); }); }}>Refresh corrections</button>
    {!editing && <button type="button" disabled={busy || pendingReview !== null || readState !== "ready"} onClick={begin}>Correct declaration</button>}
    {status && <p role="status">{status}</p>}
    {readState === "ready" && editing && <div>
      <h4>New production correction</h4>
      {retry && <p role="status">Correction not confirmed. Retry the same correction without changing its values.</p>}
      <fieldset disabled={busy || retry !== null}>
      <label>Production order<input maxLength={200} value={order} onChange={event => setOrder(event.target.value)} /></label>
      <label>Part number<input maxLength={200} value={part} onChange={event => setPart(event.target.value)} /></label>
      <label>Operation<input maxLength={200} value={operation} onChange={event => setOperation(event.target.value)} /></label>
      <label>Note<textarea maxLength={2000} value={note} onChange={event => setNote(event.target.value)} /></label>
      <label>Good quantity<input inputMode="numeric" value={good} onChange={event => setGood(event.target.value)} /></label>
      <label>Rejected quantity<input inputMode="numeric" value={rejected} onChange={event => setRejected(event.target.value)} /></label>
      <label>Correction reason<textarea required maxLength={2000} value={reason} onChange={event => setReason(event.target.value)} /></label>
      </fieldset>
      <button type="button" disabled={busy || !reason.trim()} onClick={() => { void submit(); }}>{retry ? "Retry same correction" : "Save pending correction"}</button>
      <button type="button" disabled={busy || retry !== null} onClick={() => setEditing(false)}>Cancel</button>
    </div>}
    {readState === "ready" && !editing && <>{history.length === 0 ? <p>No corrections recorded.</p> : <div style={{overflowX:"auto"}}><table aria-label="Production correction revisions"><thead><tr>{["Revision","Production order","Part number","Operation","Good","Rejected","Status","Actions / details"].map(label => <th key={label} scope="col">{label}</th>)}</tr></thead><tbody>{history.slice(currentPage * 25, (currentPage + 1) * 25).map(item => <tr key={item.revisionId}>
      <td>Revision {item.revisionNumber}</td><td>{item.productionOrder}</td><td>{item.partNumber}</td><td>{item.operation}</td><td>{item.goodQuantity ?? "Missing"}</td><td>{item.rejectedQuantity ?? "Missing"}</td><td>{reviewById.get(item.revisionId)?.decision ?? "Pending"}</td>
      <td><details><summary>Correction details</summary><p>{item.revisedBy} · {item.revisedAtUtc} · Reason: {item.correctionReason}</p>{item.note && <p>Note: {item.note}</p>}</details>
      {reviewById.get(item.revisionId)?.decisionId
        ? <details><summary>Review details</summary><p>Reviewer: {reviewById.get(item.revisionId)?.reviewedBy} · Reason: {reviewById.get(item.revisionId)?.reason}</p><p>UTC: {reviewById.get(item.revisionId)?.reviewedAtUtc}</p></details>
        : reviewTarget === item.revisionId
          ? <div><label>Review reason<textarea maxLength={2000} value={reviewReason} disabled={busy || pendingReview !== null} onChange={event => setReviewReason(event.target.value)} /></label>
              <button type="button" disabled={busy || !reviewReason.trim() || (pendingReview !== null && pendingReview.decision !== "Approved")} onClick={() => { void decide(item.revisionId, "Approved"); }}>Approve correction</button>
              <button type="button" disabled={busy || !reviewReason.trim() || (pendingReview !== null && pendingReview.decision !== "Rejected")} onClick={() => { void decide(item.revisionId, "Rejected"); }}>Reject correction</button><button type="button" disabled={busy || pendingReview !== null} onClick={() => { setReviewTarget(""); setReviewReason(""); }}>Cancel review</button></div>
          : <button type="button" disabled={busy || pendingReview !== null} onClick={() => { setReviewTarget(item.revisionId); setReviewReason(""); }}>Review correction</button>}
    </td></tr>)}</tbody></table></div>}
    <nav aria-label="Correction pagination"><button type="button" disabled={busy || pendingReview !== null || currentPage === 0} onClick={() => setPage(currentPage - 1)}>Previous corrections</button><span>Page {currentPage + 1} of {lastPage + 1}</span><button type="button" disabled={busy || pendingReview !== null || currentPage >= lastPage} onClick={() => setPage(currentPage + 1)}>Next corrections</button></nav></>}
  </div>;
}
