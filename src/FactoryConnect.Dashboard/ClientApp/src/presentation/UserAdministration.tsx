import { useCatalogPage, CatalogFilters, CatalogPagination } from "./CatalogPagination.tsx";
import { useSessionIdentity } from "./SessionGate.tsx";
import { type FormEvent, useEffect, useState } from "react";

import UserMachineAssignments from "./UserMachineAssignments.tsx";
import UserAuditHistory from "./UserAuditHistory.tsx";
import UserRoleAssignments from "./UserRoleAssignments.tsx";

interface User {
  userId: string;
  username: string;
  role: string;
  isActive: boolean;
}
const roles = ["Administrator", "Supervisor", "Manager"];
const base = "/api/auth/v1/users";

export default function UserAdministration() {
  const identity = useSessionIdentity();
  const [confirmation, setConfirmation] = useState("");
  const [view, setView] = useState<"list" | "create" | "detail" | "audit">("list");
  const [tab, setTab] = useState<"account" | "roles" | "machines" | "password">("account");
  const [users, setUsers] = useState<User[] | null>(null);
  const catalog = useCatalogPage(users ?? [], (user, query) => [user.username, user.role].some(value => value.toLowerCase().includes(query)), user => user.isActive);
  const [revision, setRevision] = useState(0);
  const [selected, setSelected] = useState<User | null>(null);
  const [mode, setMode] = useState<"create" | "access" | "password">("create");
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [role, setRole] = useState("Supervisor");
  const [active, setActive] = useState(true);
  const [loadingError, setLoadingError] = useState("");
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [saving, setSaving] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    setUsers(null);
    setLoadingError("");
    void (async () => {
      try {
        const response = await fetch(base, { credentials: "same-origin", cache: "no-store", signal: controller.signal });
        if (!response.ok) throw new Error(`Unable to load users (HTTP ${response.status}).`);
        const result = await response.json() as User[];
        if (!controller.signal.aborted) {
          setUsers(result);
        }
      } catch (cause) {
        if (!controller.signal.aborted) setLoadingError(cause instanceof Error ? cause.message : "Unable to load users.");
      }
    })();
    return () => controller.abort();
  }, [revision]);
  function select(user: User | null, nextMode: typeof mode) {
    setSelected(user);
    setMode(nextMode);
    setUsername(user?.username ?? "");
    setRole(user?.role ?? "Supervisor");
    setActive(user?.isActive ?? true);
    setPassword(""); setConfirmation("");
    setError("");
    setNotice("");
  }
  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || (mode !== "create" && !selected)) return;
    if (mode === "access" && selected?.username === identity?.username) return;
    if (mode === "password" && password !== confirmation) { setError("Passwords do not match."); return; }
    setSaving(true);
    setError("");
    setNotice("");
    const url = mode === "create" ? base : `${base}/${encodeURIComponent(selected!.userId)}/${mode}`;
    const header = mode === "create" ? "create-user" : mode === "access" ? "change-access" : "reset-password";
    const body = mode === "create" ? { username, password, role } : mode === "access" ? { role, isActive: active } : { password };
    try {
      const response = await fetch(url, {
        method: mode === "create" ? "POST" : "PUT", credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-FC-Request": header },
        body: JSON.stringify(body),
      });
      if (!response.ok) throw new Error(response.status === 409 ? "Account conflict. Refresh and check the account details." : `Unable to save user (HTTP ${response.status}).`);
      if (mode === "password" && selected?.username === identity?.username) { identity?.endSession(); return; }
      select(null, "create");
      setView("list");
      setNotice(mode === "password" ? "Password reset. Existing sessions are invalidated; sign in again if needed." : "User saved.");
      setRevision(value => value + 1);
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to save user.");
    } finally {
      setPassword(""); setConfirmation("");
      setSaving(false);
    }
  }
  if (view === "audit") return <section><button type="button" onClick={() => setView("list")}>Back to users</button><UserAuditHistory users={users ?? []} /></section>;
  if (view !== "list") return <section aria-label="User details">
    <button type="button" disabled={saving} onClick={() => { select(null, "create"); setView("list"); }}>Back to users</button>
    <h2>{view === "create" ? "Add user" : selected?.username}</h2>
    {view === "detail" && selected && <nav aria-label="User detail sections" className="supervisor-workspace-tabs">
      {([["account", "Account"], ["roles", "Roles"], ["machines", "Machine access"], ["password", "Reset password"]] as const).map(([id,label]) => <button key={id} type="button" disabled={saving} aria-pressed={tab === id} onClick={() => { select(selected, id === "password" ? "password" : "access"); setTab(id); }}>{label}</button>)}
    </nav>}
    {view === "detail" && selected && tab === "roles" ? <UserRoleAssignments key={selected.userId} user={selected} close={() => setTab("account")} /> :
      view === "detail" && selected && tab === "machines" ? <UserMachineAssignments key={selected.userId} user={selected} close={() => setTab("account")} /> :
      <form onSubmit={save} aria-label="User account editor">
      <h3>{mode === "create" ? "Create user" : mode === "access" ? `Edit access: ${username}` : `Reset password: ${username}`}</h3>
      {mode === "create" && <label>Username <input required minLength={3} maxLength={64} pattern="[A-Za-z0-9._-]+" value={username} disabled={saving} onChange={event => setUsername(event.currentTarget.value)} /></label>}
      {mode !== "password" && <label>Account role <select value={role} disabled={saving || (mode === "access" && selected?.username === identity?.username)} onChange={event => setRole(event.currentTarget.value)}>{roles.map(value => <option key={value}>{value}</option>)}</select></label>}
      {mode === "access" && <label><input type="checkbox" checked={active} disabled={saving || selected?.username === identity?.username} onChange={event => setActive(event.currentTarget.checked)} /> Active</label>}
      {mode !== "access" && <label>Password <input type="password" autoComplete="new-password" required minLength={14} maxLength={256} value={password} disabled={saving} onChange={event => setPassword(event.currentTarget.value)} /></label>}
      {mode === "password" && <label>Confirm password <input type="password" autoComplete="new-password" required minLength={14} maxLength={256} value={confirmation} disabled={saving} onChange={event => setConfirmation(event.currentTarget.value)} /></label>}
      {mode === "access" && selected?.username === identity?.username && <p>Current account access is protected.</p>}
      <button type="submit" disabled={saving || (mode === "access" && selected?.username === identity?.username)}>{saving ? "Saving…" : mode === "create" ? "Create user" : mode === "access" ? "Save access" : "Reset password"}</button>
      <button type="button" disabled={saving} onClick={() => { select(null, "create"); setView("list"); }}>Cancel</button>
      {error && <p role="alert">{error}</p>}
      {notice && <p role="status">{notice}</p>}
    </form>}
  </section>;
  return <section aria-label="User administration">
    <h2>Users</h2>
    <button type="button" onClick={() => setView("audit")}>View user audit history</button>
    <button type="button" onClick={() => { select(null, "create"); setView("create"); }}>Add user</button>
    {notice && <p role="status">{notice}</p>}

    <button type="button" onClick={() => setRevision(value => value + 1)}>Refresh users</button>
    {loadingError && <p role="alert">{loadingError}</p>}
    {!users && !loadingError && <p role="status">Loading users…</p>}
    {users && <>
      <CatalogFilters catalog={catalog} placeholder="Username or role" />
      <table><thead><tr><th scope="col">Username</th><th scope="col">Account role</th><th scope="col">Status</th><th scope="col">Actions</th></tr></thead>
        <tbody>{catalog.rows.map(user => <tr key={user.userId}>
          <td>{user.username}</td><td>{user.role}</td><td>{user.isActive ? "Active" : "Inactive"}</td>
          <td><button type="button" onClick={() => { select(user, "access"); setTab("account"); setView("detail"); }}>View / edit</button></td>
        </tr>)}</tbody></table>
      {catalog.total === 0 && <p>No matching users found.</p>}
      <CatalogPagination catalog={catalog} />
    </>}

  </section>;
}
