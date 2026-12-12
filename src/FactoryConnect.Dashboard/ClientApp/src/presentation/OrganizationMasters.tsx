import ProductionContextMasterEditor from "./ProductionContextMasterEditor.tsx";
import CncCounterBindingEditor from "./CncCounterBindingEditor.tsx";
import SignalMasterEditor from "./SignalMasterEditor.tsx";
import ProductionQuantityMasterEditor from "./ProductionQuantityMasterEditor.tsx";
import AcquisitionMasterEditor from "./AcquisitionMasterEditor.tsx";
import type { DashboardRuntimeSource } from "../application/runtime-configuration.ts";
import { type FormEvent, useEffect, useState } from "react";

interface Entity { id: string; parentId: string | null; code: string; displayName: string; isActive: boolean }
interface Page { items: Entity[]; hasMore: boolean }
const base = "/api/admin/v1/organization";
function useEntities(level: string, page: number, revision: number, parentId?: string, pageSize = 25, enabled = true, search = "", status = "") {
  const [data, setData] = useState<Page | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    if (!enabled) return;
    const controller = new AbortController();
    setData(null); setError("");
    const query = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
    if (search.trim()) query.set("search", search.trim());
    if (status) query.set("active", status);
    if (parentId) query.set("parentId", parentId);
    void (async () => {
      try {
        const response = await fetch(`${base}/${level}?${query}`, { credentials: "same-origin", cache: "no-store", signal: controller.signal });
        if (!response.ok) throw new Error(`Unable to load ${level} (HTTP ${response.status}).`);
        const result = await response.json() as Page;
        if (!controller.signal.aborted) setData(result);
      } catch (cause) {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load masters.");
      }
    })();
    return () => controller.abort();
  }, [level, page, revision, parentId, pageSize, enabled, search, status]);
  return { data, error };
}

const validMachineId = (value: string) => /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value) && value !== "00000000-0000-0000-0000-000000000000";

function Master({ level, title, parent, sources }: { level: string; title: string; parent?: Entity; sources: readonly DashboardRuntimeSource[] }) {
  const [page, setPage] = useState(1);
  const [revision, setRevision] = useState(0);
  const [pageSize, setPageSize] = useState(25);
  const [view, setView] = useState<"list" | "add" | "edit" | "detail">("list");
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState("");
  const { data, error } = useEntities(level, page, revision, parent?.id, pageSize, true, search, status);
  const [editing, setEditing] = useState<Entity | null>(null);
  const [machineId, setMachineId] = useState("");
  const [code, setCode] = useState("");
  const [name, setName] = useState("");
  const [active, setActive] = useState(true);
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState("");
  const [failure, setFailure] = useState("");
  const configuredMachines = [...new Map(sources.filter(source => /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(source.machineId)).map(source => [source.machineId.toLowerCase(), source])).values()];
  function select(entity: Entity | null) {
    setEditing(entity); setMachineId(entity?.id ?? ""); setCode(entity?.code ?? ""); setName(entity?.displayName ?? "");
    setActive(entity?.isActive ?? level !== "machines"); setMessage(""); setFailure("");
  }
  async function save(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (saving || !code.trim() || !name.trim() || (level === "machines" && !editing && !validMachineId(machineId.trim()))) return;
    setSaving(true); setFailure(""); setMessage("");
    try {
      const response = await fetch(`${base}/${level}${editing ? "/" + encodeURIComponent(editing.id) : ""}`, {
        method: editing ? "PUT" : "POST", credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-FC-Request": "write-organization" },
        body: JSON.stringify({ ...(level === "machines" ? { id: machineId.trim() } : {}), parentId: parent?.id ?? null, code: code.trim(), displayName: name.trim(), isActive: active }),
      });
      if (!response.ok) throw new Error(response.status === 409 ? "Duplicate code, missing parent or conflicting update." : `Unable to save (HTTP ${response.status}).`);
      select(null); setView("list"); setMessage("Saved."); setPage(1); setRevision(value => value + 1);
    } catch (cause) { setFailure(cause instanceof Error ? cause.message : "Unable to save."); }
    finally { setSaving(false); }
  }
  if (view !== "list") return <section aria-label={title + " details"}>
    <button type="button" disabled={saving} onClick={() => { select(null); setView("list"); }}>Back to list</button>
    <h3>{view === "add" ? "Add" : view === "edit" ? "Edit" : "View"} {title}</h3>
    {parent && <p>Parent: {parent.code} — {parent.displayName}</p>}
    {view === "detail" && editing ? <>
      <dl><dt>Code</dt><dd>{editing.code}</dd><dt>Name</dt><dd>{editing.displayName}</dd><dt>Status</dt><dd>{editing.isActive ? "Active" : "Inactive"}</dd></dl>
      <button type="button" onClick={() => setView("edit")}>Edit</button>
      {level === "machines" && <><AcquisitionMasterEditor key={editing.id} machineId={editing.id} active={editing.isActive} /><SignalMasterEditor key={"signals-" + editing.id} machineId={editing.id} /><ProductionQuantityMasterEditor key={"quantity-" + editing.id} machineId={editing.id} /><CncCounterBindingEditor key={"counter-" + editing.id} machineId={editing.id} /><ProductionContextMasterEditor key={"context-" + editing.id} machineId={editing.id} /></>}
    </> : <form onSubmit={save}>
      {level === "machines" && !editing && <>
        <label>Existing configured machine (optional)<select value={machineId} disabled={saving} onChange={event => {
          const source = configuredMachines.find(item => item.machineId === event.currentTarget.value);
          setMachineId(source?.machineId ?? ""); setName(source?.displayName ?? ""); setCode("");
        }}><option value="">Select existing machine</option>{configuredMachines.map(source => <option key={source.machineId} value={source.machineId}>{source.displayName} — {source.siteId} / {source.productionLineId}</option>)}</select></label>
        <label>Machine identity <input required value={machineId} disabled={saving} onChange={event => setMachineId(event.currentTarget.value)} /></label>
        <button type="button" disabled={saving} onClick={() => setMachineId(crypto.randomUUID())}>Generate new machine identity</button>
        <p>For an existing machine, retain its original identity. For a new machine, generate an identity. Keep new machines inactive until commissioning is ready.</p>
      </>}

      <label>Code <input required maxLength={64} value={code} disabled={saving} onChange={event => setCode(event.currentTarget.value)} /></label>
      <label>Name <input required maxLength={200} value={name} disabled={saving} onChange={event => setName(event.currentTarget.value)} /></label>
      <label><input type="checkbox" checked={active} disabled={saving} onChange={event => setActive(event.currentTarget.checked)} /> Active</label>
      <button type="submit" disabled={saving || !code.trim() || !name.trim() || (level === "machines" && !validMachineId(machineId.trim()))}>{saving ? "Saving…" : "Save"}</button>
      <button type="button" disabled={saving} onClick={() => { select(null); setView("list"); }}>Cancel</button>
      {failure && <p role="alert">{failure}</p>}{message && <p role="status">{message}</p>}
    </form>}
  </section>;
  return <section aria-label={title}>
    <h3>{title}{parent ? ` — ${parent.displayName}` : ""}</h3>
    <div className="administration-toolbar">
      <button type="button" onClick={() => { select(null); setView("add"); }}>Add {title.toLowerCase()}</button>
      <button type="button" onClick={() => setRevision(value => value + 1)}>Refresh</button>
      <label>Search<input type="search" maxLength={200} value={search} onChange={event => { setSearch(event.currentTarget.value); setPage(1); }} /></label>
      <label>Status<select value={status} onChange={event => { setStatus(event.currentTarget.value); setPage(1); }}><option value="">All</option><option value="true">Active</option><option value="false">Inactive</option></select></label>
      <label>Rows per page<select value={pageSize} onChange={event => { setPageSize(Number(event.currentTarget.value)); setPage(1); }}>{[25,50,100].map(size => <option key={size} value={size}>{size}</option>)}</select></label>
    </div>
    {message && <p role="status">{message}</p>}
    {error && <p role="alert">{error}</p>}
    {!data && !error && <p role="status">Loading…</p>}
    {data && <>
      <table><thead><tr><th scope="col">Code</th><th scope="col">Name</th><th scope="col">Status</th><th scope="col">Actions</th></tr></thead>
      <tbody>{data.items.map(entity => <tr key={entity.id}><td>{entity.code}</td><td>{entity.displayName}</td><td>{entity.isActive ? "Active" : "Inactive"}</td><td><button type="button" onClick={() => { select(entity); setView("detail"); }}>View</button><button type="button" onClick={() => { select(entity); setView("edit"); }}>Edit</button></td></tr>)}</tbody></table>
      {data.items.length === 0 && <p>No records found.</p>}
      <nav aria-label={title + " pagination"}><button type="button" disabled={page === 1} onClick={() => setPage(1)}>First</button><button type="button" disabled={page === 1} onClick={() => setPage(value => value - 1)}>Previous</button><span>Page {page} · {data.items.length} records shown</span><button type="button" disabled={!data.hasMore} onClick={() => setPage(value => value + 1)}>Next</button></nav>
    </>}
  </section>;
}

const levels = [
  { id: "companies", title: "Company" },
  { id: "sites", title: "Site" },
  { id: "departments", title: "Department" },
  { id: "production-lines", title: "Production line" },
  { id: "machines", title: "Machine" },
];

function ParentPicker({ index, target, parent, sources }: { index: number; target: number; parent?: Entity; sources: readonly DashboardRuntimeSource[] }) {
  const definition = levels[index]!;
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<Entity | null>(null);
  const { data, error } = useEntities(definition.id, page, 0, parent?.id, 25, index !== target);
  if (index === target) return <Master sources={sources} level={definition.id} title={definition.title} {...(parent ? { parent } : {})} />;
  return <>
    <div className="administration-parent">
      <label>{definition.title}
        <select value={selected?.id ?? ""} onChange={event => setSelected(data?.items.find(item => item.id === event.currentTarget.value) ?? null)}>
          <option value="">Select {definition.title.toLowerCase()}</option>
          {data?.items.map(item => <option key={item.id} value={item.id}>{item.code} — {item.displayName}{item.isActive ? "" : " (Inactive)"}</option>)}
        </select>
      </label>
      <nav aria-label={definition.title + " selection pages"}>
        <button type="button" disabled={page === 1} onClick={() => { setSelected(null); setPage(value => value - 1); }}>Previous</button>
        <span>Page {page}</span>
        <button type="button" disabled={!data?.hasMore} onClick={() => { setSelected(null); setPage(value => value + 1); }}>Next</button>
      </nav>
      {error && <p role="alert">{error}</p>}
      {!data && !error && <p role="status">Loading…</p>}
      {data?.items.length === 0 && <p>No {definition.title.toLowerCase()} records. Create one in Administration first.</p>}
    </div>
    {selected ? <ParentPicker sources={sources} key={selected.id} index={index + 1} target={target} parent={selected} /> : <p>Select a {definition.title.toLowerCase()} to continue.</p>}
  </>;
}

export default function OrganizationMasters({ level, sources }: { level: string; sources: readonly DashboardRuntimeSource[] }) {
  const target = levels.findIndex(item => item.id === level);
  if (target < 0) return null;
  return <section aria-label="Organization masters">
    <h2>{levels[target]!.title} master</h2>
    <ParentPicker sources={sources} index={0} target={target} />
  </section>;
}
