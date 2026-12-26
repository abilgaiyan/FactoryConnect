import { ProductionReportActions, productionReportAction, printProductionReport, downloadProductionReportCsv } from "../presentation/ProductionReportHeader.ts";
import { productionDayCsv } from "./production-report-csv.ts";
import type { DashboardRuntimeSource } from "./runtime-configuration.ts";
import { formatReportDate, formatReportTimestamp } from "../presentation/date-formatting.ts";
import { createElement, type ReactElement, type ReactNode, useState } from "react";

import { ProductionDayOverviewMatrix, ProductionDayEvidence } from "./ProductionDayOverviewMatrix.ts";
import type { ProductionDayOverviewViewState } from "./production-day-overview-state.ts";
import type { ProductionDayOverviewBinding } from "./use-production-day-overview.ts";

export interface ProductionDayOverviewSurfaceProps {
  readonly overview: ProductionDayOverviewBinding;
  readonly qualification?: ReactNode | ((active: boolean) => ReactNode);
  readonly printScope?: string;
  readonly sources?: readonly DashboardRuntimeSource[];
}

export function ProductionDayOverviewSurface({
  overview,
  qualification,
  printScope,
  sources,
}: ProductionDayOverviewSurfaceProps): ReactElement {
  const loading = overview.state.kind === "loading";
  const refreshing = overview.state.kind === "refreshing";
  const printReady = overview.state.kind === "success";

  const handleRefresh = () => {
    void overview.refresh();
  };

  return createElement(
    "div",
    { "aria-busy": loading || refreshing ? "true" : "false", "data-production-report-print-ready": printReady },
    createElement(ProductionReportActions, { className: "production-day-overview-controls", label: "Production day actions" },
    productionReportAction("Refresh", loading || refreshing, handleRefresh),
      productionReportAction("Print", !printReady, printProductionReport),
      productionReportAction("Print with evidence", !printReady, () => printProductionReport(true)),
      productionReportAction("Export CSV", !printReady, () => {
        if (overview.state.kind === "success") downloadProductionReportCsv(productionDayCsv(overview.state.model, sources), "factoryconnect-production-day.csv");
      })),
    overview.state.kind === "success" ? createElement("div", { className: "production-report-print-only", hidden: true },
      createElement("p", { className: "production-report-brand" }, "FactoryConnect"),
      createElement("h2", null, "Production Day"),
      createElement("p", null, "Production day: " + formatReportDate(overview.state.model.productionDay)),
      createElement("p", null, printScope ?? "Scope: reporting sources in the current selection."),
      createElement("p", null, "Printed overview; technical evidence is optional. Independently queried shift qualification is not included. Daily OEE remains provisional.")) : null,
    overview.lastSuccessfulRetrieval === null
      ? null
      : createElement(
        "p",
        null,
        `Last loaded for ${formatReportDate(overview.lastSuccessfulRetrieval.productionDay)}: ${formatReportTimestamp(overview.lastSuccessfulRetrieval.retrievedAt)}`,
      ),
    qualification === undefined
      ? createElement(ProductionDayOverviewStateView, { state: overview.state })
      : createElement(ProductionDaySections, { state: overview.state, qualification }),
  );
}

export function ProductionDayOverviewStateView({
  state,
  includeDetails = true,
}: {
  readonly state: ProductionDayOverviewViewState;
  readonly includeDetails?: boolean;
}): ReactElement {
  switch (state.kind) {
    case "idle":
    case "loading":
      return createElement("p", { role: "status" }, "Loading production-day reporting…");
    case "refreshing":
      return createElement(
        "div",
        null,
        createElement(ProductionDayOverviewMatrix, { model: state.model, includeDetails }),
        createElement("p", { role: "status" }, "Refreshing production-day reporting…"),
      );
    case "empty-factory":
      return createElement("p", null, "No machines are configured for this dashboard.");
    case "success":
      return createElement(ProductionDayOverviewMatrix, { model: state.model, includeDetails });
    case "request-invalid":
    case "reporting-failed":
    case "presentation-failed":
      return createElement("p", { role: "alert" }, state.message);
  }
}

function ProductionDaySections({ state, qualification }: { readonly state: ProductionDayOverviewViewState; readonly qualification: ReactNode | ((active: boolean) => ReactNode) }): ReactElement {
  const sections = ["Overview", "Qualification", "Evidence"] as const;
  const [section, setSection] = useState<typeof sections[number]>("Overview");
  const [evidenceVisited, setEvidenceVisited] = useState(false);
  const model = state.kind === "success" || state.kind === "refreshing" ? state.model : null;
  return createElement("div", { className: "production-day-sections" },
    createElement("nav", { className: "report-section-nav", "aria-label": "Production day report sections" },
      ...sections.map(name => createElement("button", { key: name, type: "button", "aria-pressed": section === name, onClick: () => { if (name === "Evidence") setEvidenceVisited(true); setSection(name); } }, name))),
    createElement("section", { className: "report-section-panel", "aria-label": "Production day overview", hidden: section !== "Overview" },
      createElement(ProductionDayOverviewStateView, { state, includeDetails: false })),
    createElement("section", { className: "report-section-panel", "aria-label": "Production day qualification", "data-production-report-print-exclude": true, hidden: section !== "Qualification" }, typeof qualification === "function" ? qualification(section === "Qualification" && state.kind === "success") : qualification),
    createElement("section", { className: "report-section-panel", "aria-label": "Production day evidence", "data-production-report-print-appendix": true, hidden: section !== "Evidence" },
      model === null ? createElement("p", null, "No loaded production-day evidence available.") : createElement(ProductionDayEvidence, { model, initiallyOpen: evidenceVisited })));
}
