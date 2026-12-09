import { useState } from "react";

export function useCatalogPage<T>(rows: readonly T[], matches: (row: T, query: string) => boolean, active: (row: T) => boolean) {
  const [query, setQuery] = useState("");
  const [status, setStatus] = useState("all");
  const [size, setSize] = useState(25);
  const [requested, setPage] = useState(1);
  const filtered = rows.filter(row => matches(row, query.trim().toLowerCase()) && (status === "all" || active(row) === (status === "active")));
  const last = Math.max(1, Math.ceil(filtered.length / size));
  const page = Math.min(requested, last);
  return { query, status, size, page, last, total: filtered.length, rows: filtered.slice((page - 1) * size, page * size), setPage,
    search: (value: string) => { setQuery(value); setPage(1); },
    filter: (value: string) => { setStatus(value); setPage(1); },
    resize: (value: number) => { setSize(value); setPage(1); } };
}
type CatalogControls = ReturnType<typeof useCatalogPage<unknown>>;
export function CatalogFilters({ catalog, placeholder }: { catalog: CatalogControls; placeholder: string }) {
  return <div className="administration-toolbar">
    <label>Search<input type="search" value={catalog.query} placeholder={placeholder} onChange={event => catalog.search(event.currentTarget.value)} /></label>
    <label>Status<select value={catalog.status} onChange={event => catalog.filter(event.currentTarget.value)}><option value="all">All</option><option value="active">Active</option><option value="inactive">Inactive</option></select></label>
    <label>Rows per page<select value={catalog.size} onChange={event => catalog.resize(Number(event.currentTarget.value))}>{[25,50,100].map(size => <option key={size}>{size}</option>)}</select></label>
  </div>;
}
export function CatalogPagination({ catalog }: { catalog: CatalogControls }) {
  return <nav aria-label="Catalog pagination">
    <button type="button" disabled={catalog.page === 1} onClick={() => catalog.setPage(1)}>First</button>
    <button type="button" disabled={catalog.page === 1} onClick={() => catalog.setPage(catalog.page - 1)}>Previous</button>
    <span>Page {catalog.page} of {catalog.last} · {catalog.total} matching records</span>
    <button type="button" disabled={catalog.page === catalog.last} onClick={() => catalog.setPage(catalog.page + 1)}>Next</button>
    <button type="button" disabled={catalog.page === catalog.last} onClick={() => catalog.setPage(catalog.last)}>Last</button>
  </nav>;
}
