import { createElement, type ReactElement } from "react";

import { OeeExplanation } from "./OeeExplanation.ts";
import { formatCalculatedMetric } from "./production-day-metric-formatting.ts";
import type {
  ProductionDayMetricDisplay,
  ProductionDayOverviewModel,
} from "./production-day-presentation.ts";

export interface ProductionDayOverviewMatrixProps {
  readonly model: ProductionDayOverviewModel;
  readonly includeDetails?: boolean;
}

export function ProductionDayOverviewMatrix({ model, includeDetails = true }: ProductionDayOverviewMatrixProps): ReactElement {
  const machines = model.groups.flatMap(group => group.machines);
  const calculated = machines.filter(machine => machine.metrics.oee.kind === "calculated").length;
  const summary = [
    ["Reporting sources", machines.length],
    ["Provisional OEE results", calculated],
    ["Without calculated OEE", machines.length - calculated],
    ["Production groups", model.groups.length],
  ] as const;
  return createElement(
    "div",
    { style: { overflowX: "auto" } },
    createElement("section", { "aria-label": "Production-day reporting summary", className: "production-day-summary" },
      ...summary.map(([label, value]) => createElement("div", { key: label, className: "production-day-summary-card" },
        createElement("span", null, label), createElement("strong", null, String(value))))),
    createElement("p", null, "Coverage counts are not aggregate OEE. Daily OEE remains provisional until required shift evidence is qualified."),
    ...model.groups.map((group) => createElement(
      "section",
      { key: JSON.stringify([group.groupName]) },
      model.groups.length > 1 ? createElement("h2", null, group.groupName ?? "Ungrouped") : null,
      createElement("p", { "aria-label": "OEE reporting coverage" },
        (() => {
          const calculated = group.machines.filter(machine => machine.metrics.oee.kind === "calculated").length;
          const incomplete = group.machines.length - calculated;
          return "OEE reporting: " + calculated + " of " + group.machines.length +
            " machines with provisional OEE; " + incomplete + " without a numeric daily projection. Required shift qualification is not established here.";
        })()),

      createElement("p", { "aria-label": "OEE evidence gaps by component" },
        (() => {
          const count = (key: "availability" | "performance" | "quality") =>
            group.machines.filter(machine => machine.metrics[key].kind !== "calculated").length;
          return "Evidence gaps — Availability: " + count("availability") +
            "; Performance: " + count("performance") +
            "; Quality: " + count("quality") + ".";
        })()),
      createElement("section", { "aria-label": "Machine availability comparison" },
        createElement("h3", null, "Machine availability comparison"),
        ...group.machines.map(machine => {
          const metric = machine.metrics.availability;
          const ratio = metric.kind === "calculated" && metric.unit.toLowerCase() === "ratio"
            ? Number(metric.value) : NaN;
          const valid = Number.isFinite(ratio) && ratio >= 0 && ratio <= 1;
          return createElement("div", { key: JSON.stringify([machine.processorId, machine.machineId]), className: "production-day-oee-comparison" },
            createElement("span", null, machine.displayName),
            valid ? createElement("progress", { max: 1, value: ratio, "aria-label": "Availability for " + machine.displayName, className: "production-day-oee-progress" })
              : createElement("span", null, "No plottable availability"),
            metric.kind === "calculated" ? createElement("span", { title: formatCalculatedMetric(metric) }, compactMetric(metric)) : "—");
        })),
      createElement("section", { "aria-label": "Provisional machine OEE comparison" },
        createElement("h3", null, "Provisional machine OEE comparison"),
        ...group.machines.map(machine => {
          const metric = machine.metrics.oee;
          const ratio = metric.kind === "calculated" && metric.unit.toLowerCase() === "ratio"
            ? Number(metric.value) : NaN;
          const valid = Number.isFinite(ratio) && ratio >= 0 && ratio <= 1;
          return createElement("div", {
            key: JSON.stringify([machine.processorId, machine.machineId]),
            className: "production-day-oee-comparison",
          },
            createElement("span", null, machine.displayName),
            valid
              ? createElement("progress", { max: 1, value: ratio, "aria-label": "Provisional OEE for " + machine.displayName, className: "production-day-oee-progress" })
              : createElement("span", null, "No numeric daily projection"),
            createElement("span", null, valid && metric.kind === "calculated"
              ? createElement("span", { title: formatCalculatedMetric(metric) }, compactMetric(metric) + " (provisional)") : "—"));
        })),
      createElement(
        "table",
        null,
        createElement("caption", null, model.groups.length > 1 ? `Production-day operational metrics for ${group.groupName ?? "ungrouped machines"}` : "Production-day operational metrics"),
        createElement(
          "thead",
          null,
          createElement(
            "tr",
            null,
            ...["Machine", "Availability", "Utilization", "Performance", "Quality", "OEE"].map((heading) =>
              createElement("th", { key: heading, scope: "col" }, heading),
            ),
          ),
        ),
        createElement(
          "tbody",
          null,
          ...group.machines.flatMap((machine) => {
            const key = JSON.stringify([machine.processorId, machine.machineId]);
            return [
              createElement(
                "tr",
                { key },
                createElement("th", { scope: "row" }, machine.displayName),
                metricCell(machine.metrics.availability),
                metricCell(machine.metrics.utilization),
                metricCell(machine.metrics.performance),
                metricCell(machine.metrics.quality),
                metricCell(machine.metrics.oee),
              ),
              ...(includeDetails ? [createElement("tr", { key: `${key}:details`, className: "oee-explanation-row", "data-production-report-print-appendix": true },
                createElement("td", { colSpan: 6, style: { padding: "0.75rem 1rem" } },
                  createElement(OeeExplanation, { machine, productionDay: model.productionDay })))] : []),
            ];
          }),
        ),
      ),
    )),
  );
}

function metricCell(metric: ProductionDayMetricDisplay): ReactElement {
  return createElement("td", { key: metric.metricKey }, metricContent(metric));
}

function metricContent(metric: ProductionDayMetricDisplay): ReactElement | string {
  switch (metric.kind) {
    case "calculated":
      return createElement("span", { title: formatCalculatedMetric(metric) }, compactMetric(metric) + (metric.metricKey === "oee" ? " (provisional)" : ""));
    case "unavailable":
      return stateWithReason("— Unavailable", metric.reasonCode, metric.reasonOperandName);
    case "insufficient-evidence":
      return stateWithReason("— Insufficient evidence", metric.reasonCode, metric.reasonOperandName);
    case "missing":
      return "— Missing";
  }
}

function stateWithReason(
  label: string,
  reasonCode: string | null,
  reasonOperandName: string | null,
): ReactElement {
  const reason = reasonCode === null
    ? null
    : reasonOperandName === null
      ? reasonCode
      : `${reasonCode}: ${reasonOperandName}`;

  return createElement(
    "span",
    null,
    label,
    reason === null ? null : createElement("small", { style: { display: "block" }, title: reason }, friendlyReason(reasonCode, reasonOperandName) ?? reason),
  );
}

function compactMetric(metric: Extract<ProductionDayMetricDisplay, { kind: "calculated" }>): string {
  const exact = formatCalculatedMetric(metric);
  const match = /^(-?)(\d+)\.(\d{3,})%$/.exec(exact);
  if (!match) return exact;
  const fraction = match[3]!;
  const rounded = BigInt(match[2]! + fraction.slice(0, 2)) + (fraction[2]! >= "5" ? 1n : 0n);
  // Do not present a nonzero result as zero merely because of display rounding.
  if (rounded === 0n) return exact;
  const digits = rounded.toString().padStart(3, "0");
  const compact = `${digits.slice(0, -2)}.${digits.slice(-2)}`.replace(/\.?0+$/, "");
  return `${match[1]}${compact}%`;
}

function friendlyReason(code: string | null, operand: string | null): string | null {
  if (code === "MissingReferenceTime" && operand === "IdealProductionDuration") return "Ideal production time unavailable";
  if (code === "MissingOperand" && operand === "GoodQuantity") return "Good quantity unavailable";
  if (code === "DependencyInsufficientEvidence" && operand === "Performance") return "Performance evidence unavailable";
  return null;
}

export function ProductionDayEvidence({ model, initiallyOpen = false }: { readonly model: ProductionDayOverviewModel; readonly initiallyOpen?: boolean }): ReactElement {
  return createElement("div", null,
    createElement("h2", null, "Calculation details and evidence"),
    ...model.groups.flatMap(group => group.machines.map(machine =>
      createElement("section", { key: JSON.stringify([machine.processorId, machine.machineId]) },
        createElement("h3", null, machine.displayName),
        createElement(OeeExplanation, { machine, productionDay: model.productionDay, initiallyOpen })))));
}
