import { useEffect, useState } from "react";

interface Role {
  roleId: string;
  roleName: string;
  isSystem: boolean;
  isActive: boolean;
}

export default function UserRoleAssignments({ user, close }: {
  user: { userId: string; username: string };
  close: () => void;
}) {
  const [assigned, setAssigned] = useState<Role[] | null>(null);
  const [catalog, setCatalog] = useState<{ items: Role[]; hasMore: boolean } | null>(null);
  const [page, setPage] = useState(1);
  const [revision, setRevision] = useState(0);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const base = `/api/admin/v1/users/${encodeURIComponent(user.userId)}/roles`;
  useEffect(() => {
    const controller = new AbortController();
    setAssigned(null);
    setCatalog(null);
    setError("");
    void (async () => {
      try {
        const options: RequestInit = { credentials: "same-origin", cache: "no-store", signal: controller.signal };
        const [assignmentResponse, catalogResponse] = await Promise.all([
          fetch(base, options),
          fetch(`/api/admin/v1/roles?page=${page}&pageSize=25`, options),
        ]);
        if (!assignmentResponse.ok || !catalogResponse.ok) throw new Error("Unable to load role assignments or role catalog.");
        const assignments = await assignmentResponse.json() as Role[];
        const available = await catalogResponse.json() as { items: Role[]; hasMore: boolean };
        if (!controller.signal.aborted) {
          setAssigned(assignments);
          setCatalog(available);
        }
      } catch (cause) {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load roles.");
      }
    })();
    return () => controller.abort();
  }, [base, page, revision]);
  async function change(role: Role, grant: boolean) {
    if (saving || role.isSystem || (grant && !role.isActive)) return;
    setSaving(true);
    setError("");
    setNotice("");
    try {
      const response = await fetch(`${base}/${encodeURIComponent(role.roleId)}`, {
        method: grant ? "PUT" : "DELETE", credentials: "same-origin",
        headers: { "X-FC-Request": "write-user-role" },
      });
      if (!response.ok) throw new Error(`Unable to change assignment (HTTP ${response.status}).`);
      setNotice("Assignment updated. Changed accounts must sign in again.");
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to change assignment.");
      setSaving(false);
      return;
    }
    setAssigned(null);
    setCatalog(null);
    setRevision(value => value + 1);
    setSaving(false);
  }
  return <section aria-label="User role assignments">
    <h3>Roles: {user.username}</h3>
    <button type="button" disabled={saving} onClick={close}>Close assignments</button>
    <button type="button" disabled={saving} onClick={() => setRevision(value => value + 1)}>Refresh assignments</button>
    {error && <p role="alert">{error}</p>}
    {notice && <p role="status">{notice}</p>}
    {(!assigned || !catalog) && !error && <p role="status">Loading assignments…</p>}
    {assigned && catalog && <>
      <h4>Assigned roles</h4>
      <ul>{assigned.map(role => <li key={role.roleId}>{role.roleName} — {role.isActive ? "Active" : "Inactive"} {role.isSystem ? "(System — protected)" : <button type="button" disabled={saving} onClick={() => void change(role, false)}>Remove {role.roleName}</button>}</li>)}</ul>
      {assigned.length === 0 && <p>No assigned roles.</p>}
      <h4>Available custom roles</h4>
      <ul>{catalog.items.filter(role => !role.isSystem && role.isActive && !assigned.some(item => item.roleId === role.roleId)).map(role => <li key={role.roleId}>{role.roleName} <button type="button" disabled={saving} onClick={() => void change(role, true)}>Assign {role.roleName}</button></li>)}</ul>
      <nav aria-label="Available role pagination"><button type="button" disabled={saving || page === 1} onClick={() => setPage(value => value - 1)}>Previous</button><span>Page {page}</span><button type="button" disabled={saving || !catalog.hasMore} onClick={() => setPage(value => value + 1)}>Next</button></nav>
    </>}
  </section>;
}
