import { type FormEvent, useEffect, useState } from "react";

interface AuditRow {
  auditId: number; occurredAtUtc: string; actorUserId: string; actionCode: string;
  roleId: string; targetUserId: string | null; details: string;
}
interface AuditPage { items: AuditRow[]; hasMore: boolean }
const guidPattern = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";

export default function AdministrationAudit() {
  const [open, setOpen] = useState(false);
  const [page, setPage] = useState(1);
  const [revision, setRevision] = useState(0);
  const [roleId, setRoleId] = useState("");
  const [userId, setUserId] = useState("");
  const [filter, setFilter] = useState({ roleId: "", userId: "" });
  const [data, setData] = useState<AuditPage | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    if (!open) return;
    const controller = new AbortController();
    setData(null); setError("");
    const query = new URLSearchParams({ page: String(page), pageSize: "25" });
    if (filter.roleId) query.set("roleId", filter.roleId);
    if (filter.userId) query.set("targetUserId", filter.userId);
    void (async () => {
      try {
        const response = await fetch(`/api/admin/v1/audit?${query}`, { credentials: "same-origin", cache: "no-store", signal: controller.signal });
        if (!response.ok) throw new Error(`Unable to load audit (HTTP ${response.status}).`);
        const result = await response.json() as AuditPage;
        if (!controller.signal.aborted) setData(result);
      } catch (cause) {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load audit.");
      }
    })();
    return () => controller.abort();
  }, [open, page, revision, filter]);
  function apply(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setPage(1); setFilter({ roleId: roleId.trim(), userId: userId.trim() });
  }
  return <section aria-label="Administration role audit">
    <h2>Role audit</h2>
    <button type="button" aria-expanded={open} onClick={() => { setData(null); setError(""); setOpen(value => !value); }}>{open ? "Hide role audit" : "View role audit"}</button>
    {open && <>
      <p>Role creation, changes, permissions and user-role assignments. Organization and machine-access audit are not included in this view.</p>
      <form onSubmit={apply}>
        <label>Role ID <input pattern={guidPattern} value={roleId} onChange={event => setRoleId(event.currentTarget.value)} /></label>
        <label>Target user ID <input pattern={guidPattern} value={userId} onChange={event => setUserId(event.currentTarget.value)} /></label>
        <button type="submit">Apply filters</button>
        <button type="button" onClick={() => { setRoleId(""); setUserId(""); setPage(1); setFilter({ roleId: "", userId: "" }); }}>Clear filters</button>
      </form>
      <button type="button" onClick={() => { setPage(1); setRevision(value => value + 1); }}>Refresh audit</button>
      {error && <p role="alert">{error}</p>}
      {!data && !error && <p role="status">Loading audit…</p>}
      {data && <>
        <table><thead><tr><th scope="col">Time (UTC)</th><th scope="col">Action</th><th scope="col">Actor ID</th><th scope="col">Role ID</th><th scope="col">Target user ID</th><th scope="col">Details</th></tr></thead>
        <tbody>{data.items.map(row => <tr key={row.auditId}><td><time dateTime={row.occurredAtUtc}>{row.occurredAtUtc}</time></td><td>{row.actionCode}</td><td>{row.actorUserId}</td><td>{row.roleId}</td><td>{row.targetUserId ?? "—"}</td><td>{row.details}</td></tr>)}</tbody></table>
        {data.items.length === 0 && <p>No matching audit records.</p>}
        <nav aria-label="Audit pagination"><button type="button" disabled={page === 1} onClick={() => setPage(value => value - 1)}>Previous</button><span>Page {page}</span><button type="button" disabled={!data.hasMore} onClick={() => setPage(value => value + 1)}>Next</button></nav>
      </>}
    </>}
  </section>;
}
