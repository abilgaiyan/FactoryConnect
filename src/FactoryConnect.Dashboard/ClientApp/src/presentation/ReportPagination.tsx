interface ReportPaginationProps {
  page: number;
  pageSize: number;
  total: number;
  name: string;
  onPage: (page: number) => void;
}

// Zero-based page indexes match the existing reporting panels.
export function ReportPagination({ page, pageSize, total, name, onPage }: ReportPaginationProps) {
  const last = Math.max(0, Math.ceil(total / pageSize) - 1);
  const current = Math.min(Math.max(0, page), last);
  return <nav className="report-pagination" aria-label={`${name} pagination`}>
    <span>Showing {total === 0 ? 0 : current * pageSize + 1}–{Math.min(total, (current + 1) * pageSize)} of {total}</span>
    <span>Page {current + 1} of {last + 1}</span>
    {last > 0 && <div className="report-pagination-actions">
      <button type="button" disabled={current === 0} onClick={() => onPage(0)} aria-label={`First ${name} page`}>«</button>
      <button type="button" disabled={current === 0} onClick={() => onPage(current - 1)} aria-label={`Previous ${name} page`}>‹</button>
      <button type="button" disabled={current === last} onClick={() => onPage(current + 1)} aria-label={`Next ${name} page`}>›</button>
      <button type="button" disabled={current === last} onClick={() => onPage(last)} aria-label={`Last ${name} page`}>»</button>
    </div>}
  </nav>;
}
