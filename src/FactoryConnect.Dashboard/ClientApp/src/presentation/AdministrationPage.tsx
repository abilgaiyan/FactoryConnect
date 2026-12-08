import { useEffect, useState } from "react";
import "./supervisor-preview.css";

interface Role {
  roleId: string;
  roleName: string;
  isSystem: boolean;
  isActive: boolean;
}
interface RolePage {
  items: Role[];
  hasMore: boolean;
}

export default function AdministrationPage() {
  const [page, setPage] = useState(1);
  const [data, setData] = useState<RolePage | null>(null);
  const [error, setError] = useState("");
  const [revision, setRevision] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    setData(null);
    setError("");
    void (async () => {
      try {
        const response = await fetch(`/api/admin/v1/roles?page=${page}&pageSize=25`, {
          credentials: "same-origin", cache: "no-store", signal: controller.signal,
        });
        if (!response.ok) throw new Error(`Unable to load roles (HTTP ${response.status}).`);
        const result = await response.json() as RolePage;
        if (!controller.signal.aborted) setData(result);
      } catch (cause) {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load roles.");
      }
    })();
    return () => controller.abort();
  }, [page, revision]);
  return <section className="supervisor-preview" aria-label="Administration workspace">
    <h1>Administration</h1>
    <h2>Roles</h2>
    <button type="button" onClick={() => setRevision(value => value + 1)}>Refresh</button>
    {error && <p role="alert">{error}</p>}
    {!data && !error && <p role="status">Loading roles…</p>}
    {data && <>
      <table><thead><tr><th scope="col">Role</th><th scope="col">Type</th><th scope="col">Status</th></tr></thead>
        <tbody>{data.items.map(role => <tr key={role.roleId}><td>{role.roleName}</td><td>{role.isSystem ? "System" : "Custom"}</td><td>{role.isActive ? "Active" : "Inactive"}</td></tr>)}</tbody>
      </table>
      {data.items.length === 0 && <p>No roles found.</p>}
      <nav aria-label="Role pagination">
        <button type="button" disabled={page === 1} onClick={() => setPage(value => value - 1)}>Previous</button>
        <span>Page {page}</span>
        <button type="button" disabled={!data.hasMore} onClick={() => setPage(value => value + 1)}>Next</button>
      </nav>
    </>}
  </section>;
}
