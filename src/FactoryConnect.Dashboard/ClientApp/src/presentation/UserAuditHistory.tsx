import { useEffect, useState } from "react";

interface AuditRow {
  auditId: number;
  occurredAtUtc: string;
  actorUserId: string;
  targetUserId: string;
  actionCode: string;
  previousRole: string | null;
  newRole: string | null;
  previousIsActive: boolean | null;
  newIsActive: boolean | null;
}
interface Page { items: AuditRow[]; nextBeforeAuditId: number | null }
interface User { userId: string; username: string }

function access(role: string | null, active: boolean | null) {
  return role === null && active === null ? "—" : `${role ?? "—"} / ${active === null ? "—" : active ? "Active" : "Inactive"}`;
}

export default function UserAuditHistory({ users }: { users: User[] }) {
  const [target, setTarget] = useState("");
  const [cursors, setCursors] = useState<(number | null)[]>([null]);
  const [revision, setRevision] = useState(0);
  const [data, setData] = useState<Page | null>(null);
  const [error, setError] = useState("");
  const cursor = cursors[cursors.length - 1];
  useEffect(() => {
    const controller = new AbortController();
    setData(null); setError("");
    const query = new URLSearchParams({ pageSize: "25" });
    if (target) query.set("targetUserId", target);
    if (cursor !== null) query.set("beforeAuditId", String(cursor));
    void (async () => {
      try {
        const response = await fetch("/api/auth/v1/users/audit?" + query, { credentials: "same-origin", cache: "no-store", signal: controller.signal });
        if (!response.ok) throw new Error(`Unable to load user audit (HTTP ${response.status}).`);
        const result = await response.json() as Page;
        if (!controller.signal.aborted) setData(result);
      } catch (cause) {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load user audit.");
      }
    })();
    return () => controller.abort();
  }, [target, cursor, revision]);
  const name = (id: string) => users.find(user => user.userId === id)?.username ?? id;
  return <section aria-label="User audit history">
    <h2>User audit history</h2>
    <label>Target user <select value={target} onChange={event => { setData(null); setTarget(event.currentTarget.value); setCursors([null]); }}>
      <option value="">All users</option>
      {users.map(user => <option key={user.userId} value={user.userId}>{user.username}</option>)}
    </select></label>
    <button type="button" onClick={() => { setData(null); setCursors([null]); setRevision(value => value + 1); }}>Refresh audit</button>
    {error && <p role="alert">{error}</p>}
    {!data && !error && <p role="status">Loading user audit…</p>}
    {data && <>
      <table><thead><tr><th scope="col">Time (UTC)</th><th scope="col">Actor</th><th scope="col">Target</th><th scope="col">Action</th><th scope="col">Previous access</th><th scope="col">New access</th></tr></thead>
      <tbody>{data.items.map(row => <tr key={row.auditId}>
        <td><time dateTime={row.occurredAtUtc}>{row.occurredAtUtc}</time></td>
        <td title={row.actorUserId}>{name(row.actorUserId)}</td><td title={row.targetUserId}>{name(row.targetUserId)}</td>
        <td>{row.actionCode === "UserCreated" ? "User created" : row.actionCode === "AccessChanged" ? "Access changed" : row.actionCode === "PasswordReset" ? "Password reset" : row.actionCode}</td>
        <td>{access(row.previousRole, row.previousIsActive)}</td><td>{access(row.newRole, row.newIsActive)}</td>
      </tr>)}</tbody></table>
      {data.items.length === 0 && <p>No audit records.</p>}
      <nav aria-label="User audit pagination">
        <button type="button" disabled={cursors.length === 1} onClick={() => { setData(null); setCursors(values => values.slice(0, -1)); }}>Previous</button>
        <span>Page {cursors.length}</span>
        <button type="button" disabled={data.nextBeforeAuditId === null} onClick={() => { setData(null); setCursors(values => [...values, data.nextBeforeAuditId]); }}>Next</button>
      </nav>
    </>}
  </section>;
}
