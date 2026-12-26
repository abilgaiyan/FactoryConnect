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

interface ReportDateProps {
  readonly productionDay: string;
  readonly isValid: (day: string) => boolean;
  readonly onChange: (day: string) => void;
}

export function ProductionReportDate({ productionDay, isValid, onChange }: ReportDateProps) {
  return createElement("div", { "data-production-report-region": "date" },
    createElement("label", { htmlFor: "production-report-date" }, "Production day"),
    createElement("input", {
      id: "production-report-date", type: "date", value: isValid(productionDay) ? productionDay : "",
      onChange: (event: import("react").ChangeEvent<HTMLInputElement>) => {
        const day = event.currentTarget.value;
        if (day !== productionDay && isValid(day)) onChange(day);
      },
    }));
}

// Report owners decide readiness; the shared control enforces it at invocation.
export function productionReportAction(label: "Refresh" | "Print" | "Print with evidence" | "Export CSV", disabled: boolean, invoke: () => void | Promise<void>) {
  return createElement("button", { type: "button", disabled, onClick: () => {
    if (!disabled) void invoke();
  } }, label);
}

// Print the loaded primary report, expanding only its own evidence disclosures.
export function printProductionReport(detailed = false, invoke: () => void = () => window.print()): void {
  const report = document.querySelector('[data-production-report-print-ready="true"]');
  if (!report) return;
  if (report.hasAttribute("data-production-report-print-mode")) return;
  report.setAttribute("data-production-report-print-mode", detailed ? "detailed" : "management");
  const closed = detailed ? [...report.querySelectorAll<HTMLDetailsElement>("details:not([open])")]
    .filter(detail => !detail.closest("[data-production-report-print-exclude]")) : [];
  const restore = () => {
    window.removeEventListener("afterprint", restore);
    report.removeAttribute("data-production-report-print-mode");
    for (const detail of closed) detail.open = false;
  };
  for (const detail of closed) detail.open = true;
  window.addEventListener("afterprint", restore, { once: true });
  try {
    invoke();
  } catch (error) {
    restore();
    throw error;
  }
}

export function downloadProductionReportCsv(csv: string, filename: string): void {
  const url = URL.createObjectURL(new Blob([csv], { type: "text/csv;charset=utf-8" }));
  const anchor = document.createElement("a");
  try {
    anchor.href = url;
    anchor.download = filename;
    document.body.appendChild(anchor);
    anchor.click();
  } finally {
    anchor.remove();
    URL.revokeObjectURL(url);
  }
}
