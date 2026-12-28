import { candidates, exactVerificationStatus } from "../application/verification-candidates.ts";
import { useEffect, useRef, useState } from "react";
import type { ReportingClient } from "../api/reporting/index.ts";
import type { DashboardRuntimeSource } from "../application/runtime-configuration.ts";
import { queryAuthoritativeProductionDay, type AuthoritativeProductionDayResult } from "../application/production-day-reporting.ts";
import { prepareVerification, readVerificationProgress, cancelVerification, VerificationRequestError,
  type VerificationMode, type VerificationProgress, type VerificationOutcome } from "../api/verification-requests.ts";

type Item = AuthoritativeProductionDayResult["items"][number];
type Action = ReturnType<typeof prepareVerification>;
const labels = { Queued: "Queued", Running: "Running", CancellationRequested: "Cancellation requested",
  Cancelled: "Cancelled", Completed: "Completed", Failed: "Failed" };
const outcomeLabels: Record<VerificationOutcome, string> = {
  Verified: "Verified", IntegrityDiscrepancy: "Integrity discrepancy",
  MissingHistoricalAuthority: "Missing historical authority", UnsupportedCodec: "Unsupported codec",
  OperationalFailure: "Operational failure", Cancelled: "Cancelled"
};
type ResultStatus = "Pending" | "Verified" | "Invalid" | "unavailable" | "error";

export default function VerificationControls({ sources, client }: {
  sources: readonly DashboardRuntimeSource[]; client: ReportingClient;
}) {
  const [machine, setMachine] = useState("");
  const [day, setDay] = useState("");
  const [items, setItems] = useState<Item[] | null>(null);
  const [index, setIndex] = useState("");
  const [mode, setMode] = useState<VerificationMode>("PendingOnly");
  const [action, setAction] = useState<Action>();
  const [sent, setSent] = useState(false);
  const [accepted, setAccepted] = useState(false);
  const [progress, setProgress] = useState<VerificationProgress>();
  const [resultStatus, setResultStatus] = useState<ResultStatus>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const session = useRef<AbortController | null>(null);
  const locked = useRef(false);
  useEffect(() => {
    const controller = new AbortController();
    session.current = controller;
    return () => controller.abort();
  }, []);
  const source = machine === "" ? undefined : sources[Number(machine)];
  const selected = index === "" ? undefined : items?.[Number(index)];
  const state = progress?.executionState;
  const done = state === "Completed" || state === "Cancelled" || state === "Failed";

  function clearSelection() {
    setItems(null); setIndex(""); setMode("PendingOnly"); setError("");
    setAction(undefined); setSent(false); setAccepted(false); setProgress(undefined); setResultStatus(undefined);
  }

  async function run(work: (signal: AbortSignal) => Promise<void>, message: string) {
    const signal = session.current?.signal;
    if (!signal || signal.aborted || locked.current) return;
    locked.current = true;
    setBusy(true); setError("");
    try { await work(signal); }
    catch (failure) {
      if (!signal.aborted) setError(failure instanceof VerificationRequestError &&
        (failure.status === 401 || failure.status === 403) ? "Sign in with administrator access to continue." : message);
    } finally {
      locked.current = false;
      if (!signal.aborted) setBusy(false);
    }
  }

  function load() {
    if (!source || !day || action) return;
    clearSelection();
    void run(async signal => {
      const result = await queryAuthoritativeProductionDay(day, [source], client, { signal, shareInFlight: false });
      if (!signal.aborted) setItems(candidates(result.items, source, day));
    }, "Unable to load results. Check the production date and reporting access.");
  }

  function review() {
    if (!selected || action || !session.current) return;
    try {
      setError("");
      setAction(prepareVerification(selected, mode, session.current.signal));
    } catch { setError("Cannot prepare this result. Check the result identity and secure browser connection."); }
  }

  async function refreshResult(signal: AbortSignal) {
    if (!source || !selected) { setResultStatus("unavailable"); return; }
    setResultStatus(undefined);
    try {
      const result = await queryAuthoritativeProductionDay(day, [source], client, { signal, shareInFlight: false });
      if (!signal.aborted) setResultStatus(exactVerificationStatus(result.items, source, day, selected) ?? "unavailable");
    } catch {
      if (!signal.aborted) setResultStatus("error");
    }
  }

  async function applyProgress(next: VerificationProgress, signal: AbortSignal) {
    if (signal.aborted) return;
    if (progress && (next.eventNumber < progress.eventNumber ||
        (next.eventNumber === progress.eventNumber && (state !== next.executionState ||
          next.attemptRecorded !== progress.attemptRecorded || next.attemptOutcome !== progress.attemptOutcome))))
      throw new Error();
    setAccepted(true); setProgress(next);
    if (next.executionState === "Completed" || next.executionState === "Cancelled" || next.executionState === "Failed")
      await refreshResult(signal);
  }

  function submit() {
    if (!action || accepted) return;
    void run(async signal => {
      setSent(true);
      await action.submit();
      if (signal.aborted) return;
      setAccepted(true);
      const next = await readVerificationProgress(action.requestId, signal);
      await applyProgress(next, signal);
    }, "Unable to confirm progress. Check this request or retry using the same request ID.");
  }

  function update(cancel: boolean) {
    if (!action || !sent || done) return;
    void run(async signal => {
      const next = await (cancel ? cancelVerification : readVerificationProgress)(action.requestId, signal);
      await applyProgress(next, signal);
    }, "Unable to confirm the latest state. Check progress again.");
  }

  return <section className="verification-controls" aria-labelledby="verify-one">
    <h2 id="verify-one">Verify a production day result</h2>
    <p>Choose one machine and date. Loading results does not start verification.</p>
    <fieldset disabled={busy || !!action}>
      <legend>Report selection</legend>
      <label>Machine<select value={machine} onChange={e => { clearSelection(); setMachine(e.target.value); }}>
        <option value="">Choose a machine</option>
        {sources.map((s, i) => <option key={i} value={i}>{s.displayName} · {s.machineId}</option>)}
      </select></label>
      <label>Production date<input type="date" value={day} onInput={e => { clearSelection(); setDay(e.currentTarget.value); }} /></label>
      <button type="button" disabled={!source || !day} onClick={load}>Load results</button>
      {items && items.length > 0 && <>
        <label>Archived result<select value={index} onChange={e => {
          setIndex(e.target.value); setMode("PendingOnly"); setError("");
        }}>
          <option value="">Choose a metric</option>
          {items.map((item, i) => <option key={i} value={i}>{item.metricKey} · {item.historicalVerificationStatus} · {item.resultId?.slice(0, 12)}</option>)}
        </select></label>
        <label>Verification mode<select value={mode} onChange={e => setMode(e.target.value === "Reverify" ? "Reverify" : "PendingOnly")}>
          <option value="PendingOnly">Pending only</option><option value="Reverify">Reverify explicitly</option>
        </select></label>
      </>}
    </fieldset>
    {items?.length === 0 && <p role="status">No results with a supported verification identity for this selection.</p>}
    {selected && <>
      <p>Archived result <code>{selected.resultId}</code></p>
      <p>{mode === "PendingOnly" ? "Skip this result if it is already resolved." :
        "Run verification again, even if this result was previously verified."}</p>
      {!action && <button type="button" disabled={busy} onClick={review}>Review request</button>}
    </>}
    {action && <>
      <p>Request ID <code>{action.requestId}</code></p>
      {!sent && <p>Confirm verification of the selected {selected?.metricKey} result for {source?.displayName} on {day}.</p>}
      {sent && <p role="status">Execution · {state ? labels[state] : accepted ? "Accepted" : "Awaiting confirmation"}</p>}
      {done && progress && <>
        <p role="status">Attempt outcome · {progress.attemptOutcome ? outcomeLabels[progress.attemptOutcome] : "No linked attempt recorded"}</p>
        {progress.executionState === "Completed" && progress.attemptRecorded === false && mode === "PendingOnly" &&
          <p>Pending-only requests may skip results that are already resolved.</p>}
        <p>The selection above shows the status when results were loaded. Attempt outcome and refreshed result status are independent.</p>
        <p role="status">Refreshed result status · {resultStatus === "unavailable" ? "Exact result status unavailable in this report" :
          resultStatus === "error" ? "Unable to refresh" : resultStatus ?? "Checking…"}</p>
      </>}
      <div>
        {!accepted && <button type="button" disabled={busy} onClick={submit}>{sent ? "Retry submission" : "Confirm verification"}</button>}
        {sent && !done && <button type="button" disabled={busy} onClick={() => update(false)}>Check progress</button>}
        {(state === "Running" || state === "Queued") &&
          <button type="button" disabled={busy} onClick={() => update(true)}>Cancel request</button>}
        {done && <button type="button" disabled={busy} onClick={() => void run(refreshResult, "Unable to refresh the selected result.")}>Refresh result status</button>}
        <button type="button" disabled={busy} onClick={clearSelection}>{!sent ? "Discard draft" : done ? "New selection" : "Leave tracking"}</button>
      </div>
      {sent && !done && <p>Leaving this screen stops tracking. Submitted work may continue.</p>}
    </>}
    {busy && <p role="status">Working…</p>}
    {error && <p role="alert">{error}</p>}
  </section>;
}
