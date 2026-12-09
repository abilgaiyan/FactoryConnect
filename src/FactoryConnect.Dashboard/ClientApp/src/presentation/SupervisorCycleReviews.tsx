import { useEffect, useMemo, useState } from "react";

type Scope = { machineId: string; shiftScheduleAssignmentId: string; shiftId: string; startsAtUtc: string; endsAtUtc: string };
type Revision = { cycleRevisionId: string; revisionNumber: number; idealCycleSeconds: number; productionOrder: string | null; partNumber: string | null; operation: string | null };
type Review = { reviewId: string; cycleRevisionId: string; decision: number; reviewedBy: string; reviewedAtUtc: string };
export function SupervisorCycleReviews({scope, history}: {scope: Scope; history: Revision[]}) {
  const [reviews, setReviews] = useState<Review[] | null>(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [refresh, setRefresh] = useState(0);
  const [filter, setFilter] = useState("all");
  const [page, setPage] = useState(0);
  const [pending, setPending] = useState<{cycleRevisionId: string; body: string; accepted: boolean} | null>(null);
  const url = "/api/supervisor/v1/machines/" + encodeURIComponent(scope.machineId) + "/ideal-cycle-reviews";
  const fields = {assignmentId: scope.shiftScheduleAssignmentId, shiftId: scope.shiftId, shiftStartsAtUtc: scope.startsAtUtc, shiftEndsAtUtc: scope.endsAtUtc};
  const query = new URLSearchParams(fields).toString();
  useEffect(() => {
    const controller = new AbortController();
    setReviews(null); setError("");
    void fetch(url + "?" + query, {signal: controller.signal, cache:"no-store", redirect:"error"})
      .then(async response => {
        if (!response.ok) throw new Error("Review history unavailable (HTTP " + response.status + ")");
        const data: unknown = await response.json();
        if (!Array.isArray(data) || !data.every(r => r && typeof r.reviewId === "string" && typeof r.cycleRevisionId === "string" && (r.decision === 0 || r.decision === 1) && typeof r.reviewedBy === "string" && typeof r.reviewedAtUtc === "string") ||
            new Set(data.map(r => r.cycleRevisionId)).size !== data.length) throw new Error("Invalid review history");
        if (!controller.signal.aborted) setReviews(data);
      }).catch(e => { if (!controller.signal.aborted) setError(String(e)); });
    return () => controller.abort();
  }, [url, query, refresh]);
  const key = (r: Revision) => JSON.stringify([r.productionOrder,r.partNumber,r.operation]);
  const byId = useMemo(() => new Map(reviews?.map(r => [r.cycleRevisionId,r])), [reviews]);
  const accepted = useMemo(() => {
    const result = new Map<string, Revision>();
    for (const r of history) if (byId.get(r.cycleRevisionId)?.decision === 0) {
      const previous = result.get(key(r));
      if (!previous || previous.revisionNumber < r.revisionNumber) result.set(key(r),r);
    }
    return result;
  }, [history, byId]);
  const filtered = useMemo(() => history.filter(r => filter === "all" || (filter === "pending" ? !byId.has(r.cycleRevisionId) : byId.get(r.cycleRevisionId)?.decision === (filter === "accepted" ? 0 : 1))), [history, filter, byId]);
  const pageCount = Math.max(1, Math.ceil(filtered.length / 25));
  const currentPage = Math.min(page, pageCount - 1);
  async function submit(r: Revision, isAccepted: boolean) {
    if (busy || !reviews || byId.has(r.cycleRevisionId) || (pending && (pending.cycleRevisionId !== r.cycleRevisionId || pending.accepted !== isAccepted))) return;
    const body = pending?.body ?? JSON.stringify({...fields, reviewId:crypto.randomUUID(), cycleRevisionId:r.cycleRevisionId,isAccepted});
    setPending({cycleRevisionId:r.cycleRevisionId,body,accepted:isAccepted}); setBusy(true); setError("");
    try {
      const response = await fetch(url,{method:"POST",headers:{"Content-Type":"application/json"},body,redirect:"error"});
      if (!response.ok) {
        if ([400,401,403,409,422].includes(response.status)) {setPending(null);setRefresh(n=>n+1);}
        throw new Error("Review not confirmed (HTTP " + response.status + ")");
      }
      setPending(null);setRefresh(n=>n+1);
    } catch(e) {setError(String(e));} finally {setBusy(false);}
  }
  return <section aria-label="Ideal cycle reviews">
    <h3>Ideal cycle reviews</h3>
    <p>Accept or reject overrides. Accepted values may contribute to demonstration OEE; canonical qualification remains separate.</p>
    <button type="button" disabled={busy} onClick={()=>setRefresh(n=>n+1)}>Reload reviews</button>
    {error && <p role="alert">{error}</p>}
    {reviews && <><label>Review status <select value={filter} onChange={e=>{setFilter(e.target.value);setPage(0);}}>
      <option value="all">All revisions</option><option value="pending">Pending review</option><option value="accepted">Accepted</option><option value="rejected">Rejected</option>
    </select></label><p>{filtered.length} matching revisions</p></>}
    {!reviews ? <p>Review history not available.</p> : filtered.length > 0 && <div style={{overflowX:"auto"}}><table aria-label="Ideal cycle review revisions">
      <thead><tr>{["Production order","Part number","Operation","Revision","Cycle (sec/piece)","Status","Actions / review details"].map(label=><th key={label} scope="col">{label}</th>)}</tr></thead>
      <tbody>{filtered.slice(currentPage*25,(currentPage+1)*25).map(r => {
        const review = byId.get(r.cycleRevisionId);
        const status = review ? review.decision === 1 ? "Rejected" : accepted.get(key(r))?.cycleRevisionId === r.cycleRevisionId ? "Accepted — current" : "Accepted — superseded" : "Pending review";
        return <tr key={r.cycleRevisionId}>
          <td>{r.productionOrder ?? "No order"}</td><td>{r.partNumber ?? "No part"}</td><td>{r.operation ?? "No operation"}</td>
          <td>{r.revisionNumber}</td><td>{r.idealCycleSeconds}</td><td>{status}</td>
          <td>{review ? <details><summary>Review details</summary><p>Reviewed by {review.reviewedBy}</p><p>UTC: {review.reviewedAtUtc}</p></details> :
            <div style={{display:"flex",gap:"8px",flexWrap:"wrap"}}>
              <button type="button" disabled={busy || Boolean(pending && (pending.cycleRevisionId !== r.cycleRevisionId || !pending.accepted))} onClick={()=>void submit(r,true)}>Accept</button>
              <button type="button" disabled={busy || Boolean(pending && (pending.cycleRevisionId !== r.cycleRevisionId || pending.accepted))} onClick={()=>void submit(r,false)}>Reject</button>
            </div>}</td>
        </tr>;
      })}</tbody>
    </table></div>}
    {reviews && filtered.length === 0 && <p>No matching ideal cycle revisions.</p>}
    {reviews && pageCount > 1 && <div><button type="button" disabled={currentPage===0} onClick={()=>setPage(currentPage-1)}>Previous</button> <span>Page {currentPage+1} of {pageCount}</span> <button type="button" disabled={currentPage+1>=pageCount} onClick={()=>setPage(currentPage+1)}>Next</button></div>}
    {pending && <p role="alert">Review outcome uncertain. Reload or retry the same decision.</p>}
  </section>;
}
