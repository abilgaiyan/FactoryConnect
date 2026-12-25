import { createElement, type ReactNode } from "react";

interface ReportHeaderRegionProps {
  readonly className: string;
  readonly label?: string;
  readonly role?: "group";
  readonly children?: ReactNode;
}

// Keep report-specific controls and handlers owned by their existing surfaces.
export function ProductionReportFilters({ className, label, role, children }: ReportHeaderRegionProps) {
  return createElement("div", { className, "aria-label": label, role, "data-production-report-region": "filters" }, children);
}

export function ProductionReportActions({ className, label, children }: ReportHeaderRegionProps) {
  return createElement("div", { className, "aria-label": label, "data-production-report-region": "actions" }, children);
}
