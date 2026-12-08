import { useEffect, useState } from "react";

interface Machine { id: string; code: string; displayName: string; isActive: boolean }
interface Assignment { machineId: string; code: string; displayName: string; isActive: boolean }
interface Page<T> { items: T[]; hasMore: boolean }

export default function UserMachineAssignments({ user, close }: {
  user: { userId: string; username: string; isActive: boolean; role: string };
  close: () => void;
}) {
  const base = `/api/admin/v1/users/${encodeURIComponent(user.userId)}/machines`;
  const [assignedPage, setAssignedPage] = useState(1);
  const [catalogPage, setCatalogPage] = useState(1);
  const [assigned, setAssigned] = useState<Page<Assignment> | null>(null);
  const [catalog, setCatalog] = useState<Page<Machine> | null>(null);
  const [revision, setRevision] = useState(0);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    setAssigned(null); setCatalog(null); setError("");
    void (async () => {
      try {
        const options: RequestInit = { credentials: "same-origin", cache: "no-store", signal: controller.signal };
        const [a, c] = await Promise.all([
          fetch(`${base}?page=${assignedPage}&pageSize=25`, options),
          fetch(`/api/admin/v1/organization/machines?page=${catalogPage}&pageSize=25`, options),
        ]);
        if (!a.ok || !c.ok) throw new Error("Unable to load machine assignments or machine catalog.");
        const assignments = await a.json() as Page<Assignment>;
        const machines = await c.json() as Page<Machine>;
        if (!controller.signal.aborted) { setAssigned(assignments); setCatalog(machines); }
      } catch (cause) {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load machines.");
      }
    })();
    return () => controller.abort();
  }, [base, assignedPage, catalogPage, revision]);
  async function change(id: string, grant: boolean) {
    if (saving || (grant && !user.isActive)) return;
    setSaving(true); setError(""); setNotice("");
    try {
      const response = await fetch(`${base}/${encodeURIComponent(id)}`, {
        method: grant ? "PUT" : "DELETE", credentials: "same-origin",
        headers: { "X-FC-Request": "write-machine-access" },
      });
      if (!response.ok) throw new Error(`Unable to change machine assignment (HTTP ${response.status}).`);
      setNotice("Assignment saved. Changed accounts must sign in again.");
      setAssigned(null); setCatalog(null); setAssignedPage(1); setRevision(value => value + 1);
    } catch (cause) { setError(cause instanceof Error ? cause.message : "Unable to save assignment."); }
    finally { setSaving(false); }
  }
  return <section aria-label="User machine assignments">
    <h3>Machines: {user.username}</h3>
    <p>Explicit assignments apply when machine access enforcement is enabled. Administrators can access all active registered machines in active hierarchies.</p>
    <button type="button" disabled={saving} onClick={close}>Close machine assignments</button>
    <button type="button" disabled={saving} onClick={() => setRevision(value => value + 1)}>Refresh machines</button>
    {error && <p role="alert">{error}</p>}{notice && <p role="status">{notice}</p>}
    {(!assigned || !catalog) && !error && <p role="status">Loading machines…</p>}
    {assigned && catalog && <>
      <h4>Assigned machines</h4>
      <table><thead><tr><th>Code</th><th>Name</th><th>Status</th><th>Action</th></tr></thead>
        <tbody>{assigned.items.map(machine => <tr key={machine.machineId}><td>{machine.code}</td><td>{machine.displayName}</td><td>{machine.isActive ? "Active" : "Inactive"}</td><td><button type="button" disabled={saving} onClick={() => void change(machine.machineId, false)}>Remove {machine.code}</button></td></tr>)}</tbody>
      </table>
      {!assigned.items.length && <p>No assignments on this page.</p>}
      <nav aria-label="Assigned machine pagination"><button type="button" disabled={saving || assignedPage === 1} onClick={() => setAssignedPage(value => value - 1)}>Previous</button><span>Page {assignedPage}</span><button type="button" disabled={saving || !assigned.hasMore} onClick={() => setAssignedPage(value => value + 1)}>Next</button></nav>
      <h4>Registered machines</h4>
      <p>Assigning an already assigned machine does not duplicate the assignment.</p>
      <table><thead><tr><th>Code</th><th>Name</th><th>Status</th><th>Action</th></tr></thead>
        <tbody>{catalog.items.map(machine => <tr key={machine.id}><td>{machine.code}</td><td>{machine.displayName}</td><td>{machine.isActive ? "Active" : "Inactive"}</td><td><button type="button" disabled={saving || !user.isActive || !machine.isActive || assigned.items.some(item => item.machineId === machine.id)} onClick={() => void change(machine.id, true)}>Assign {machine.code}</button></td></tr>)}</tbody>
      </table>
      {!catalog.items.length && <p>No registered machines on this page.</p>}
      <nav aria-label="Registered machine pagination"><button type="button" disabled={saving || catalogPage === 1} onClick={() => setCatalogPage(value => value - 1)}>Previous</button><span>Page {catalogPage}</span><button type="button" disabled={saving || !catalog.hasMore} onClick={() => setCatalogPage(value => value + 1)}>Next</button></nav>
    </>}
  </section>;
}
