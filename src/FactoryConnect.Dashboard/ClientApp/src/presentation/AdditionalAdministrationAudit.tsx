import { useEffect, useState } from "react";

type AuditRow = { auditId: number; occurredAtUtc: string; actorUserId: string } & (
  { entityType: string; entityId: string; actionCode: string; parentId: string | null; code: string; displayName: string; isActive: boolean } |
  { targetUserId: string; machineId: string; isAssigned: boolean }
);
interface Page { items: AuditRow[]; hasMore: boolean }

function AuditTable({ kind, title }: { kind: string; title: string }) {
  const [open, setOpen] = useState(false);
  const [page, setPage] = useState(1);
  const [revision, setRevision] = useState(0);
  const [data, setData] = useState<Page | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    if (!open) return;
    const controller = new AbortController();
    setData(null); setError("");
    void (async () => {
      try {
        const response = await fetch(`/api/admin/v1/audit/${kind}?page=${page}&pageSize=25`, { credentials: "same-origin", cache: "no-store", signal: controller.signal });
        if (!response.ok) throw new Error(`Unable to load audit (HTTP ${response.status}).`);
        const result = await response.json() as Page;
        if (!controller.signal.aborted) setData(result);
      } catch (cause) {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load audit.");
      }
    })();
    return () => controller.abort();
  }, [kind, open, page, revision]);
  return <section aria-label={title}>
    <h2>{title}</h2>
    <button type="button" aria-expanded={open} onClick={() => { setData(null); setError(""); setOpen(value => !value); }}>{open ? "Hide" : "View"} {title}</button>
    {open && <>
      <button type="button" onClick={() => { setPage(1); setRevision(value => value + 1); }}>Refresh</button>
      {error && <p role="alert">{error}</p>}
      {!data && !error && <p role="status">Loading audit…</p>}
      {data && <>
        <table><thead><tr><th scope="col">Time (UTC)</th><th scope="col">Actor ID</th><th scope="col">Action</th><th scope="col">Details</th></tr></thead>
        <tbody>{data.items.map(row => <tr key={row.auditId}><td><time dateTime={row.occurredAtUtc}>{row.occurredAtUtc}</time></td><td>{row.actorUserId}</td>
          {"entityType" in row ? <><td>{row.actionCode} {row.entityType}</td><td>{row.code} — {row.displayName} ({row.isActive ? "Active" : "Inactive"}); ID: {row.entityId}; Parent: {row.parentId ?? "—"}</td></> :
          <><td>{row.isAssigned ? "Assigned" : "Removed"}</td><td>User: {row.targetUserId}; Machine: {row.machineId}</td></>}
        </tr>)}</tbody></table>
        {data.items.length === 0 && <p>No audit records.</p>}
        <nav aria-label={title + " pagination"}><button type="button" disabled={page === 1} onClick={() => setPage(value => value - 1)}>Previous</button><span>Page {page}</span><button type="button" disabled={!data.hasMore} onClick={() => setPage(value => value + 1)}>Next</button></nav>
      </>}
    </>}
  </section>;
}
export default function AdditionalAdministrationAudit() {
  return <><AuditTable kind="organization" title="Organization audit" /><AuditTable kind="machine-access" title="Machine access audit" /></>;
}
