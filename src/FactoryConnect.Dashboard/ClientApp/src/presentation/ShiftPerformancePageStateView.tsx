import type { ReactNode } from "react";
import { ProductionReportActions, productionReportAction, downloadProductionReportCsv } from "./ProductionReportHeader.ts";
import { shiftPerformanceCsv } from "../application/production-report-csv.ts";
import type { ShiftPerformancePageState } from "../application/shift-performance-page-state.ts";
import { ShiftPerformanceOverviewView, ShiftPerformanceFilters, useShiftFilters, filterShiftPerformanceOverview } from "./ShiftPerformanceOverviewView.tsx";

export interface ShiftPerformancePageStateViewProps {
  readonly state: ShiftPerformancePageState;
  readonly actions?: ReactNode;
}

export function ShiftPerformancePageStateView({ state, actions }: ShiftPerformancePageStateViewProps) {
  return <PersistentShiftReport key={state.productionDay} state={state} actions={actions} />;
}

function PersistentShiftReport({ state, actions }: ShiftPerformancePageStateViewProps) {
  const filters = useShiftFilters();
  return <>
    <ShiftPerformanceFilters overview={state.kind === "success" ? state.overview : undefined} filters={filters} />
    {actions && <ProductionReportActions className="production-report-actions" label="Shift performance actions">
      {actions}
      {productionReportAction("Export CSV", state.kind !== "success" || state.isRefreshing, () => {
        if (state.kind === "success" && !state.isRefreshing) downloadProductionReportCsv(shiftPerformanceCsv(filterShiftPerformanceOverview(state.overview, filters)), "factoryconnect-shift-performance.csv");
      })}
    </ProductionReportActions>}
    {renderContent(state, filters)}
  </>;
}

function renderContent(state: ShiftPerformancePageState, filters: ReturnType<typeof useShiftFilters>) {
  switch (state.kind) {
    case "loading":
      return <p role="status">Loading shift performance…</p>;
    case "success":
      return (
        <>
          <ShiftPerformanceOverviewView key={state.overview.productionDay} overview={state.overview} refreshing={state.isRefreshing} filters={filters} />
          {state.isRefreshing
            ? <p role="status" aria-live="polite">Refreshing shift performance…</p>
            : null}
        </>
      );
    case "invalid-request":
      return <p role="alert">{state.message}</p>;
    case "roster-coverage-required":
      return (
        <p role="alert">
          Shift roster coverage is required for machine {state.machineId} at site {state.siteId} on {state.businessDate}.
        </p>
      );
    case "transport-failure":
      return <p role="alert">{state.message}</p>;
    case "presentation-contract-failure":
      return (
        <>
          <p role="alert">{state.message}</p>
          {state.isRefreshing
            ? <p role="status" aria-live="polite">Refreshing shift performance…</p>
            : null}
        </>
      );
  }
}
