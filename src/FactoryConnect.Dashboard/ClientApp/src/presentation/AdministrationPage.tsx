import VerificationControls from "./VerificationControls.tsx";
import type { ReportingClient } from "../api/reporting/index.ts";
import type { DashboardRuntimeSource } from "../application/runtime-configuration.ts";
import { type FormEvent, useEffect, useRef, useState } from "react";
import "./supervisor-preview.css";
import "./administration.css";
import UserAdministration from "./UserAdministration.tsx";
import OrganizationMasters from "./OrganizationMasters.tsx";
import AdditionalAdministrationAudit from "./AdditionalAdministrationAudit.tsx";
import AdministrationAudit from "./AdministrationAudit.tsx";
import { MasterContent } from "./MastersPage.tsx";
import RolePermissions from "./RolePermissions.tsx";
import VerificationMonitor from "./VerificationMonitor.tsx";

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

const groups = [
  { title: "Organization", items: [["companies", "Companies"], ["sites", "Sites"], ["departments", "Departments"], ["production-lines", "Production lines"], ["machines", "Machines"]] },
  { title: "Production & planning", items: [["parts", "Parts"], ["operations", "Operations"], ["schedule", "Shifts & breaks"], ["downtime", "Downtime reasons"]] },
  { title: "Users & security", items: [["users", "Users & machine access"], ["roles", "Roles & permissions"], ["audit", "Audit history"]] },
  { title: "Monitoring", items: [["verification", "Historical verification"]] },
  { title: "System configuration", items: [["general", "General configuration"]] },
] as const;

export default function AdministrationPage({ sources, reportingClient, initialSection = "companies" }: { reportingClient: ReportingClient; sources: readonly DashboardRuntimeSource[]; initialSection?: string }) {
  const [section, setSection] = useState<string>(initialSection);
  const [expanded, setExpanded] = useState<string[]>(() => groups.filter(group => group.items.some(([id]) => id === initialSection)).map(group => group.title));
  const contentRef = useRef<HTMLDivElement>(null);
  function navigate(id: string) {
    setSection(id);
    contentRef.current?.scrollIntoView({ block: "start" });
  }
  return <section className="supervisor-preview administration-workspace" aria-label="Administration workspace">
    <h1>Administration</h1>
    <div className="administration-layout">
      <nav aria-label="Administration sections" className="administration-navigation">
        {groups.map(group => {
          const open = expanded.includes(group.title);
          const current = group.items.some(([id]) => id === section);
          return <div key={group.title} className="administration-nav-group">
            <button className="administration-group-toggle" type="button" aria-expanded={open} onClick={() => setExpanded(previous => open ? previous.filter(title => title !== group.title) : [...previous, group.title])}>{open ? "▾" : "▸"} {group.title}{current && !open ? " •" : ""}</button>
            {open && group.items.map(([id, label]) => <button key={id} type="button" aria-current={section === id ? "page" : undefined} onClick={() => navigate(id)}>{label}</button>)}
          </div>;
        })}
      </nav>
      <div className="administration-content" ref={contentRef}>
        {section === "verification" ? <><VerificationMonitor /><VerificationControls sources={sources} client={reportingClient} /></> : section === "users" ? <UserAdministration /> : section === "roles" ? <Roles /> : section === "audit" ? <><h2>Audit history</h2><AdministrationAudit /><AdditionalAdministrationAudit /></> : ["parts", "operations", "schedule", "downtime", "general"].includes(section) ? <MasterContent key={section} section={section} /> : <OrganizationMasters key={section} level={section} sources={sources} />}
      </div>
    </div>
  </section>;
}

function Roles() {
  const [permissionRole, setPermissionRole] = useState<Role | null>(null);
  const [view, setView] = useState<"list" | "add" | "edit" | "detail">("list");
  const [pageSize, setPageSize] = useState(25);
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState("");
  const [page, setPage] = useState(1);
  const [data, setData] = useState<RolePage | null>(null);
  const [error, setError] = useState("");
  const [revision, setRevision] = useState(0);
  const [editing, setEditing] = useState<Role | null>(null);
  const [roleName, setRoleName] = useState("");
  const [active, setActive] = useState(true);
  const [saving, setSaving] = useState(false);
  const [writeError, setWriteError] = useState("");
  const [notice, setNotice] = useState("");
  function selectRole(role: Role | null) {
    setEditing(role);
    setRoleName(role?.roleName ?? "");
    setActive(role?.isActive ?? true);
    setWriteError("");
    setNotice("");
  }
  async function saveRole(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || editing?.isSystem || !roleName.trim() || roleName.trim().length > 64) return;
    setSaving(true);
    setWriteError("");
    setNotice("");
    try {
      const response = await fetch(editing ? `/api/admin/v1/roles/${encodeURIComponent(editing.roleId)}` : "/api/admin/v1/roles", {
        method: editing ? "PUT" : "POST",
        credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-FC-Request": "write-role" },
        body: JSON.stringify({ roleName: roleName.trim(), isActive: active }),
      });
      if (!response.ok) throw new Error(response.status === 409 ? "Role name already exists or the role cannot be changed." : `Unable to save role (HTTP ${response.status}).`);
      selectRole(null);
      setView("list");
      setNotice("Role saved.");
      setPage(1);
      setRevision(value => value + 1);
    } catch (cause) {
      setWriteError(cause instanceof Error ? cause.message : "Unable to save role.");
    } finally {
      setSaving(false);
    }
  }
  useEffect(() => {
    const controller = new AbortController();
    setData(null);
    setError("");
    void (async () => {
      try {
        const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
        if (search.trim()) query.set("search", search.trim());
        if (status) query.set("active", status);
        const response = await fetch(`/api/admin/v1/roles?${query}`, {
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
  }, [page, revision, pageSize, search, status]);
  if (view === "detail" && permissionRole) return <section aria-label="Role details">
    <h2>{permissionRole.roleName}</h2>
    <p>{permissionRole.isSystem ? "Protected system role" : "Custom role"} · {permissionRole.isActive ? "Active" : "Inactive"}</p>
    <RolePermissions key={permissionRole.roleId} role={permissionRole} close={() => { setPermissionRole(null); setView("list"); }} />
  </section>;
  if (view === "add" || view === "edit") return <section aria-label="Role editor">
    <button type="button" disabled={saving} onClick={() => { selectRole(null); setView("list"); }}>Back to roles</button>
    <form onSubmit={saveRole} aria-label={editing ? "Edit custom role" : "Create custom role"}>
      <h3>{editing ? "Edit custom role" : "Create custom role"}</h3>
      <label htmlFor="admin-role-name">Role name</label>
      <input id="admin-role-name" required maxLength={64} value={roleName} disabled={saving} onChange={event => setRoleName(event.currentTarget.value)} />
      <label><input type="checkbox" checked={active} disabled={saving} onChange={event => setActive(event.currentTarget.checked)} /> Active</label>
      <button type="submit" disabled={saving || !roleName.trim()}>{saving ? "Saving…" : editing ? "Save changes" : "Create role"}</button>
      <button type="button" disabled={saving} onClick={() => { selectRole(null); setView("list"); }}>Cancel</button>
      {writeError && <p role="alert">{writeError}</p>}
      {notice && <p role="status">{notice}</p>}
    </form>
  </section>;
  return <section aria-label="Roles and permissions">
    <h2>Roles</h2>
    <div className="administration-toolbar">
    <button type="button" onClick={() => { selectRole(null); setView("add"); }}>Add role</button>
    <label>Search<input type="search" maxLength={200} value={search} onChange={event => { setSearch(event.currentTarget.value); setPage(1); }} /></label>
      <label>Status<select value={status} onChange={event => { setStatus(event.currentTarget.value); setPage(1); }}><option value="">All</option><option value="true">Active</option><option value="false">Inactive</option></select></label>
      <label>Rows per page<select value={pageSize} onChange={event => { setPageSize(Number(event.currentTarget.value)); setPage(1); }}>{[25,50,100].map(size => <option key={size} value={size}>{size}</option>)}</select></label>
    <button type="button" onClick={() => setRevision(value => value + 1)}>Refresh</button>
    </div>
    {notice && <p role="status">{notice}</p>}
    {error && <p role="alert">{error}</p>}
    {!data && !error && <p role="status">Loading roles…</p>}
    {data && <>
      <table><thead><tr><th scope="col">Role</th><th scope="col">Type</th><th scope="col">Status</th><th scope="col">Actions</th></tr></thead>
        <tbody>{data.items.map(role => <tr key={role.roleId}><td>{role.roleName}</td><td>{role.isSystem ? "System" : "Custom"}</td><td>{role.isActive ? "Active" : "Inactive"}</td><td>{role.isSystem ? "Protected" : <button type="button" disabled={saving} onClick={() => { selectRole(role); setView("edit"); }}>Edit {role.roleName}</button>} <button type="button" onClick={() => { setPermissionRole(role); setView("detail"); }}>Permissions for {role.roleName}</button></td></tr>)}</tbody>
      </table>
      {data.items.length === 0 && <p>No roles found.</p>}
      <nav aria-label="Role pagination">
        <button type="button" disabled={page === 1} onClick={() => setPage(1)}>First</button>
        <button type="button" disabled={page === 1} onClick={() => setPage(value => value - 1)}>Previous</button>
        <span>Page {page}</span>
        <button type="button" disabled={!data.hasMore} onClick={() => setPage(value => value + 1)}>Next</button>
      </nav>
    </>}
  </section>;
}
