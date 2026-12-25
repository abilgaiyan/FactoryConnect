import { ProductionReportActions } from "../presentation/ProductionReportHeader.ts";
import { formatReportDate, formatReportTimestamp } from "../presentation/date-formatting.ts";
import { createElement, type ChangeEvent, type ReactElement, type ReactNode, useState } from "react";

import { ProductionDayOverviewMatrix, ProductionDayEvidence } from "./ProductionDayOverviewMatrix.ts";
import { isProductionDaySelection } from "./production-day-reporting.ts";
import type { ProductionDayOverviewViewState } from "./production-day-overview-state.ts";
import type { ProductionDayOverviewBinding } from "./use-production-day-overview.ts";

export interface ProductionDayOverviewSurfaceProps {
  readonly productionDay: string;
  readonly overview: ProductionDayOverviewBinding;
  readonly onProductionDayChange: (day: string) => void;
  readonly qualification?: ReactNode;
}

export function ProductionDayOverviewSurface({
  productionDay,
  overview,
  onProductionDayChange,
  qualification,
}: ProductionDayOverviewSurfaceProps): ReactElement {
  const loading = overview.state.kind === "loading";
  const refreshing = overview.state.kind === "refreshing";

  const handleProductionDayChange = (event: ChangeEvent<HTMLInputElement>) => {
    const nextProductionDay = event.currentTarget.value;
    if (isProductionDaySelection(nextProductionDay) && nextProductionDay !== productionDay) {
      onProductionDayChange(nextProductionDay);
    }
  };

  const handleRefresh = () => {
    void overview.refresh();
  };

  return createElement(
    "div",
    { "aria-busy": loading || refreshing ? "true" : "false" },
    createElement(ProductionReportActions, { className: "production-day-overview-controls", label: "Production day actions" },
    createElement("label", { htmlFor: "production-day-overview-selector" }, "Production day"),
    createElement("input", {
      id: "production-day-overview-selector",
      name: "production-day-overview-selector",
      type: "date",
      value: productionDay,
      onChange: handleProductionDayChange,
    }),
    createElement("button", {
      type: "button",
      onClick: handleRefresh,
      disabled: loading || refreshing,
    }, "Refresh")),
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

function ProductionDaySections({ state, qualification }: { readonly state: ProductionDayOverviewViewState; readonly qualification: ReactNode }): ReactElement {
  const sections = ["Overview", "Qualification", "Evidence"] as const;
  const [section, setSection] = useState<typeof sections[number]>("Overview");
  const model = state.kind === "success" || state.kind === "refreshing" ? state.model : null;
  return createElement("div", { className: "production-day-sections" },
    createElement("nav", { className: "report-section-nav", "aria-label": "Production day report sections" },
      ...sections.map(name => createElement("button", { key: name, type: "button", "aria-pressed": section === name, onClick: () => setSection(name) }, name))),
    createElement("section", { className: "report-section-panel", "aria-label": "Production day overview", hidden: section !== "Overview" },
      createElement(ProductionDayOverviewStateView, { state, includeDetails: false })),
    createElement("section", { className: "report-section-panel", "aria-label": "Production day qualification", hidden: section !== "Qualification" }, qualification),
    createElement("section", { className: "report-section-panel", "aria-label": "Production day evidence", hidden: section !== "Evidence" },
      model === null ? createElement("p", null, "No loaded production-day evidence available.") : createElement(ProductionDayEvidence, { model })));
}
