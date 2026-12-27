import { useEffect, useState } from "react";

const labels = {
  Verified: "Verified",
  IntegrityDiscrepancy: "Integrity discrepancy",
  MissingHistoricalAuthority: "Missing historical authority",
  UnsupportedCodec: "Unsupported codec",
  OperationalFailure: "Operational failure",
  Cancelled: "Cancelled",
};
const outcomes = Object.keys(labels) as (keyof typeof labels)[];
type Row = { attemptCount: number; latestCompletionUtc: string };
type Summary = { start: string; end: string; rows: Map<string, Row>; total: number };

// Preserve the API's seven fractional digits when checking the exclusive end.
function utc(value: unknown) {
  if (typeof value !== "string") throw new Error();
  const parts = /^(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d)(?:\.(\d{1,7}))?(?:Z|\+00:00)$/.exec(value);
  if (!parts || new Date(parts[1] + "Z").toISOString().slice(0, 19) !== parts[1]) throw new Error();
  return parts[1] + "." + (parts[2] ?? "").padEnd(7, "0") + "Z";
}

export function decodeAttempts(value: unknown): Summary {
  if (!value || typeof value !== "object" || !("fromInclusiveUtc" in value) ||
      !("toExclusiveUtc" in value) || !("outcomes" in value) || !Array.isArray(value.outcomes)) throw new Error();
  const start = utc(value.fromInclusiveUtc);
  const end = utc(value.toExclusiveUtc);
  if (Date.parse(end) - Date.parse(start) !== 86400000 || start.slice(19) !== end.slice(19)) throw new Error();
  const rows = new Map<string, Row>();
  let total = 0;
  for (const item of value.outcomes) {
    if (!item || typeof item.outcome !== "string" || !Object.hasOwn(labels, item.outcome) ||
        rows.has(item.outcome) || !Number.isSafeInteger(item.attemptCount) || item.attemptCount < 1) throw new Error();
    const latestCompletionUtc = utc(item.latestCompletionUtc);
    if (latestCompletionUtc < start || latestCompletionUtc >= end) throw new Error();
    total += item.attemptCount;
    if (!Number.isSafeInteger(total)) throw new Error();
    rows.set(item.outcome, { attemptCount: item.attemptCount, latestCompletionUtc });
  }
  return { start, end, rows, total };
}

function stamp(utcTime: string) {
  return <time dateTime={utcTime}>{utcTime.slice(0, 19).replace("T", " ")}</time>;
}

export default function VerificationMonitor() {
  const [revision, setRevision] = useState(0);
  const [result, setResult] = useState<Summary | string | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    const signal = controller.signal;
    async function load() {
      try {
        const response = await fetch("/api/admin/v1/verification/attempts", {
          credentials: "same-origin", cache: "no-store", redirect: "error", signal,
        });
        if (signal.aborted) return;
        if (response.status === 401 || response.status === 403) {
          setResult(response.status === 401 ? "Sign in again to view verification attempts." :
            "You do not have permission to view verification attempts.");
          return;
        }
        if (!response.ok) throw new Error();
        const summary = decodeAttempts(await response.json());
        if (!signal.aborted) setResult(summary);
      } catch {
        if (!signal.aborted) setResult("Unable to load verification attempts. Refresh to try again.");
      }
    }
    void load();
    return () => controller.abort();
  }, [revision]);

  return <section aria-labelledby="verification-heading">
    <div className="administration-toolbar">
      <h2 id="verification-heading">Historical verification</h2>
      <button type="button" disabled={result === null} onClick={() => {
        setResult(null);
        setRevision(previous => previous + 1);
      }}>Refresh</button>
    </div>
    <p>Completed attempts across all contracts in the last 24 hours. Retries count separately.
      These totals cannot establish the current verification status of a report.</p>
    {result === null ? <p role="status">Loading verification attempts…</p> :
      typeof result === "string" ? <p role="alert">{result}</p> : <>
        <p>UTC window from {stamp(result.start)} to {stamp(result.end)} (exclusive)</p>
        {result.total === 0 ? <p role="status">No completed attempts in this window.</p> :
          <table>
            <caption>{result.total.toLocaleString()} completed attempts</caption>
            <thead><tr><th scope="col">Outcome</th><th scope="col">Attempts</th>
              <th scope="col">Latest completion (UTC)</th></tr></thead>
            <tbody>{outcomes.map(key => {
              const row = result.rows.get(key);
              return <tr key={key}><th scope="row">{labels[key]}</th>
                <td>{(row?.attemptCount ?? 0).toLocaleString()}</td>
                <td>{row ? stamp(row.latestCompletionUtc) : "—"}</td></tr>;
            })}</tbody>
          </table>}
      </>}
  </section>;
}
