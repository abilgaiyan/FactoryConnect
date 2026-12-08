import { useEffect, useState } from "react";

const editableCodes = ["OperationalRead", "SupervisorWrite"] as const;

export default function RolePermissions({ role, close }: {
  role: { roleId: string; roleName: string; isSystem: boolean };
  close: () => void;
}) {
  const [codes, setCodes] = useState<string[] | null>(null);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const url = `/api/admin/v1/roles/${encodeURIComponent(role.roleId)}/permissions`;
  useEffect(() => {
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetch(url, { credentials: "same-origin", cache: "no-store", signal: controller.signal });
        if (!response.ok) throw new Error(`Unable to load permissions (HTTP ${response.status}).`);
        const result = await response.json() as unknown;
        if (!Array.isArray(result) || !result.every(code => typeof code === "string")) throw new Error("Invalid permission response.");
        if (!controller.signal.aborted) setCodes(result);
      } catch (cause) {
        if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : "Unable to load permissions.");
      }
    })();
    return () => controller.abort();
  }, [url]);
  const unsupported = codes?.some(code => !editableCodes.some(allowed => allowed === code)) ?? false;
  async function save() {
    if (role.isSystem || !codes || saving || unsupported) return;
    setSaving(true);
    setError("");
    setNotice("");
    try {
      const response = await fetch(url, {
        method: "PUT", credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-FC-Request": "write-role-permissions" },
        body: JSON.stringify({ permissionCodes: codes }),
      });
      if (!response.ok) throw new Error(`Unable to save permissions (HTTP ${response.status}).`);
      setNotice("Permissions saved.");
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : "Unable to save permissions.");
    } finally {
      setSaving(false);
    }
  }
  return <section aria-label="Role permissions">
    <h3>Permissions: {role.roleName}</h3>
    <button type="button" disabled={saving} onClick={close}>Close permissions</button>
    {error && <p role="alert">{error}</p>}
    {notice && <p role="status">{notice}</p>}
    {!codes && !error && <p role="status">Loading permissions…</p>}
    {codes && (role.isSystem || unsupported ? <>
      <p>{role.isSystem ? "System role permissions are protected." : "Unrecognized permissions are present; editing is disabled."}</p>
      <ul>{codes.map(code => <li key={code}>{code}</li>)}</ul>
      {codes.length === 0 && <p>No permissions assigned.</p>}
    </> : <>
      {editableCodes.map(code => <label key={code}><input type="checkbox" disabled={saving} checked={codes.includes(code)} onChange={event => {
        const checked = event.currentTarget.checked;
        setCodes(current => current === null ? null : checked ? [...current, code] : current.filter(value => value !== code));
        setNotice("");
      }} /> {code === "OperationalRead" ? "Operational Read" : "Supervisor Write"}</label>)}
      <button type="button" disabled={saving} onClick={() => void save()}>{saving ? "Saving…" : "Save permissions"}</button>
    </>)}
  </section>;
}
