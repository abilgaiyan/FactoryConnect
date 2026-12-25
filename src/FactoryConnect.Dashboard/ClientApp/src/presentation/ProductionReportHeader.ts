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
export function productionReportAction(label: "Refresh" | "Print" | "Export CSV", disabled: boolean, invoke: () => void | Promise<void>) {
  return createElement("button", { type: "button", disabled, onClick: () => {
    if (!disabled) void invoke();
  } }, label);
}
