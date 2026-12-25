import "./presentation/production-day-sections.css";
import { ProductionReportFilters } from "./presentation/ProductionReportHeader.ts";
import { lazy, Suspense } from "react";
import { CommissioningPage } from "./presentation/CommissioningPage.tsx";
import { overviewReturn } from "./routing/overview-return.ts";
import { ManagementOverviewPage } from "./presentation/ManagementOverviewPage.tsx";
import { MachineCounterReportPage } from "./presentation/MachineCounterReportPage.tsx";
import { MachineActivityReportPage } from "./presentation/MachineActivityReportPage.tsx";
import { formatReportDate } from "./presentation/date-formatting.ts";
import { FleetStatusPage } from "./presentation/FleetStatusPage.tsx";
import { DateRangePage } from "./presentation/DateRangePage.tsx";
import {
  type FormEvent,
  type MouseEvent,
  type PropsWithChildren,
  useState,
  useMemo,
} from "react";

import { productionDayScope } from "./application/production-day-scope.ts";
import type { DashboardApplicationRuntime } from "./application/application-runtime.ts";
import { dailyReportPath } from "./application/daily-report-navigation.ts";
import { productionDayPath } from "./application/production-day-navigation.ts";
import { ProductionDayShiftQualification } from "./presentation/ProductionDayShiftQualification.tsx";
import { ProductionDayOverviewSurface } from "./application/ProductionDayOverviewSurface.ts";
import { isProductionDaySelection } from "./application/production-day-reporting.ts";
import {
  isShiftPerformanceProductionDaySelection,
  shiftPerformancePath,
} from "./application/shift-performance-navigation.ts";
import { useDailyReport } from "./application/use-daily-report.ts";
import { useProductionDayOverview } from "./application/use-production-day-overview.ts";
import { useShiftPerformanceOverview } from "./application/use-shift-performance-overview.ts";
import { DailyReportPage } from "./presentation/DailyReportPage.tsx";
import { ShiftPerformancePage } from "./presentation/ShiftPerformancePage.tsx";
import { MachineCurrentStatePage } from "./presentation/MachineCurrentStatePage.tsx";
import { useMachineCurrentState } from "./application/use-machine-current-state.ts";
import { routePath, type ApplicationRoute } from "./routing/application-route.ts";
import { shouldHandleApplicationNavigation } from "./routing/navigation-policy.ts";
import { useApplicationRouter } from "./routing/use-application-router.ts";

import { useSessionRole } from "./presentation/SessionGate.tsx";

const AdministrationPage = lazy(() => import("./presentation/AdministrationPage.tsx"));
const SupervisorWorkspace = lazy(() => import("./presentation/SupervisorWorkspace.tsx"));

export interface AppProps {
  readonly runtime: DashboardApplicationRuntime;
}

export function App({ runtime }: AppProps) {
  const { route, navigate } = useApplicationRouter();
  const role = useSessionRole();
  const supervisorAllowed = role !== "Manager";
  const commissioningAllowed = role === null || role === "Administrator";
  const denied = ((route.kind === "administration" || route.kind === "masters") && role !== "Administrator") || (route.kind === "supervisor" && !supervisorAllowed) || ((route.kind === "commissioning" || route.kind === "masters") && !commissioningAllowed);
  const returnToOverview = overviewReturn(window.location.search, runtime.configuration.sources);

  return (
    <div className="dashboard-shell">
      <header>
        <a href="#main-content">Skip to content</a>
        <p>FactoryConnect</p>
        <div className="dashboard-site-heading" aria-label="Configured reporting groups and sites">
          {[...new Set(runtime.configuration.sources.map(source =>
            source.groupName ?? 'Group not configured',
          ))].map(label => <span key={label}>{label}</span>)}
        </div>
        <nav aria-label="Dashboard">
          {role === "Administrator" && <ApplicationLink href="/administration" navigate={navigate} current={route.kind === "administration" || route.kind === "masters"}>Administration</ApplicationLink>}
          {supervisorAllowed && <ApplicationLink href="/supervisor" navigate={navigate} current={route.kind === "supervisor"}>Supervisor</ApplicationLink>}
          {commissioningAllowed && <ApplicationLink href="/commissioning" navigate={navigate} current={route.kind === "commissioning"}>Commissioning</ApplicationLink>}{" "}
          <ApplicationLink href="/overview" navigate={navigate} current={route.kind === "overview"}>Overview</ApplicationLink>{" "}
          <ApplicationLink href="/fleet" navigate={navigate} current={route.kind === "fleet"}>Fleet status</ApplicationLink>{" "}
          <ApplicationLink href="/reports/range" navigate={navigate} current={route.kind === "dateRange"}>Date-range report</ApplicationLink>{" "}
          <ApplicationLink href="/" navigate={navigate} current={route.kind === "productionDayOverview"}>
            Production days
          </ApplicationLink>
        </nav>
      </header>
      <main id="main-content">
        {returnToOverview && <ApplicationLink href={returnToOverview} navigate={navigate}>Back to selected overview</ApplicationLink>}
        {denied ? <p role="alert">This workspace is not available for your role.</p> : <RouteView route={route} navigate={navigate} runtime={runtime} />}
      </main>
    </div>
  );
}

interface ApplicationLinkProps extends PropsWithChildren {
  readonly href: string;
  readonly current?: boolean;
  readonly navigate: (href: string) => void;
}

function ApplicationLink({ href, current = false, navigate, children }: ApplicationLinkProps) {
  const handleClick = (event: MouseEvent<HTMLAnchorElement>) => {
    const anchor = event.currentTarget;
    if (!shouldHandleApplicationNavigation(event, {
      href: anchor.href,
      target: anchor.target,
      hasDownload: anchor.hasAttribute("download"),
    }, window.location.origin)) {
      return;
    }

    event.preventDefault();
    navigate(anchor.href);
  };

  return <a href={href} aria-current={current ? "page" : undefined} onClick={handleClick}>{children}</a>;
}

interface RouteViewProps {
  readonly route: ApplicationRoute;
  readonly navigate: (href: string) => void;
  readonly runtime: DashboardApplicationRuntime;
}

function RouteView({ route, navigate, runtime }: RouteViewProps) {
  switch (route.kind) {
    case "supervisor": return <Suspense fallback={<p role="status">Loading Supervisor…</p>}><SupervisorWorkspace runtime={runtime} /></Suspense>;
    case "administration": return <Suspense fallback={<p role="status">Loading Administration…</p>}><AdministrationPage sources={runtime.configuration.sources} /></Suspense>;
    case "masters": return <Suspense fallback={<p role="status">Loading Masters…</p>}><AdministrationPage key="legacy-masters" initialSection="parts" sources={runtime.configuration.sources} /></Suspense>;
    case "commissioning": return <CommissioningPage sources={runtime.configuration.sources} />;
    case "overview": return <ManagementOverviewPage runtime={runtime} search={route.search} navigate={navigate} />;
    case "fleet": return <FleetStatusPage runtime={runtime} />;
    case "dateRange": return <DateRangePage key={window.location.search} runtime={runtime} />;
    case "productionDayOverview":
      return <ProductionDaySelection navigate={navigate} sourceCount={runtime.configuration.sources.length} />;
    case "productionDayDetail":
      return <ProductionDayDetail productionDay={route.productionDay} navigate={navigate} runtime={runtime} />;
    case "shiftPerformance":
      return <ShiftPerformanceSelection key={route.productionDay} productionDay={route.productionDay} navigate={navigate} runtime={runtime} />;
    case "machineDetail":
      return <MachineDetail key={route.machineId} machineId={route.machineId} navigate={navigate} runtime={runtime} />;
    case "machineActivity":
      return <MachineDetail key={`activity:${route.machineId}`} view="activity" machineId={route.machineId} navigate={navigate} runtime={runtime} />;
    case "machineCounter":
      return <MachineDetail key={`counter:${route.machineId}`} view="counter" machineId={route.machineId} navigate={navigate} runtime={runtime} />;
    case "dailyReport":
      return <DailyReportSelection key={route.productionDay} productionDay={route.productionDay} navigate={navigate} runtime={runtime} />;
    case "notFound":
      return <section aria-labelledby="route-title"><RouteContext current="Not found" navigate={navigate} /><h1 id="route-title">Page not found</h1><p>The dashboard has no route for this path.</p><code>{route.path}</code></section>;
  }
}

interface ProductionDaySelectionProps {
  readonly navigate: (href: string) => void;
  readonly sourceCount: number;
}

function ProductionDaySelection({ navigate, sourceCount }: ProductionDaySelectionProps) {
  const [productionDay, setProductionDay] = useState("");
  const handleSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (isProductionDaySelection(productionDay)) {
      navigate(productionDayPath(productionDay));
    }
  };

  return (
    <section aria-labelledby="route-title">
      <h1 id="route-title">Production days</h1>
      <p>{sourceCount} configured reporting source{sourceCount === 1 ? "" : "s"}.</p>
      <form onSubmit={handleSubmit}>
        <label htmlFor="production-day">Production day</label>
        <input id="production-day" name="production-day" type="date" required value={productionDay} onChange={(event) => setProductionDay(event.currentTarget.value)} />
        <button type="submit">Load reporting data</button>
      </form>
    </section>
  );
}

function ProductionReportNavigation({ productionDay, navigate, current }: {
  readonly productionDay: string;
  readonly navigate: (href: string) => void;
  readonly current: "day" | "daily" | "shift";
}) {
  return <nav aria-label="Production-day views" className="production-report-navigation">
    <ApplicationLink href={productionDayPath(productionDay)} navigate={navigate} current={current === "day"}>Production day</ApplicationLink>
    <ApplicationLink href={dailyReportPath(productionDay)} navigate={navigate} current={current === "daily"}>Daily report</ApplicationLink>
    <ApplicationLink href={shiftPerformancePath(productionDay)} navigate={navigate} current={current === "shift"}>Shift performance</ApplicationLink>
  </nav>;
}

interface ProductionDayDetailProps {
  readonly productionDay: string;
  readonly navigate: (href: string) => void;
  readonly runtime: DashboardApplicationRuntime;
}

function ProductionDayDetail({ productionDay, navigate, runtime }: ProductionDayDetailProps) {
  return (
    <section aria-labelledby="route-title">
      <RouteContext current="Production day" navigate={navigate} />
      <h1 id="route-title">Production day</h1>
      {isProductionDaySelection(productionDay)
        ? (
          <>
            <ProductionReportNavigation productionDay={productionDay} navigate={navigate} current="day" />
            <ProductionDayOverviewVertical
              key={productionDay}
              productionDay={productionDay}
              runtime={runtime}
              onProductionDayChange={(nextProductionDay) => navigate(productionDayPath(nextProductionDay))}
            />
          </>
        )
        : <p role="alert">The selected production day is not a valid calendar date.</p>}
    </section>
  );
}

interface ShiftPerformanceSelectionProps {
  readonly productionDay: string;
  readonly navigate: (href: string) => void;
  readonly runtime: DashboardApplicationRuntime;
}

function ShiftPerformanceSelection({ productionDay, navigate, runtime }: ShiftPerformanceSelectionProps) {
  const validSelection = isShiftPerformanceProductionDaySelection(productionDay);
  const [selectedProductionDay, setSelectedProductionDay] = useState(validSelection ? productionDay : "");

  const handleSubmit = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    if (isShiftPerformanceProductionDaySelection(selectedProductionDay)) {
      navigate(shiftPerformancePath(selectedProductionDay));
    }
  };

  return (
    <section aria-labelledby="route-title">
      <RouteContext current="Shift performance" navigate={navigate} />
      <h1 id="route-title">Shift performance</h1>
      {validSelection
        ? (
          <>
            <p>Selected production day: <time dateTime={productionDay}>{formatReportDate(productionDay)}</time></p>
            <ProductionReportNavigation productionDay={productionDay} navigate={navigate} current="shift" />
          </>
        )
        : <p role="alert">The selected production day is not a valid calendar date.</p>}
      <form onSubmit={handleSubmit}>
        <label htmlFor="shift-production-day">Production day</label>
        <input
          id="shift-production-day"
          name="shift-production-day"
          type="date"
          required
          value={selectedProductionDay}
          onChange={(event) => setSelectedProductionDay(event.currentTarget.value)}
        />
        <button type="submit">Select production day</button>
      </form>
      {validSelection
        ? <ShiftPerformanceVertical productionDay={productionDay} runtime={runtime} />
        : null}
    </section>
  );
}

interface MachineDetailProps {
  readonly view?: "status" | "activity" | "counter";
  readonly machineId: string;
  readonly navigate: (href: string) => void;
  readonly runtime: DashboardApplicationRuntime;
}

function MachineDetail({ machineId, navigate, runtime, view = "status" }: MachineDetailProps) {
  const source = runtime.configuration.sources.find(
    candidate => candidate.machineId.toLowerCase() === machineId.toLowerCase(),
  );

  const overviewContext = new URLSearchParams(window.location.search).get("overview");
  const contextSearch = overviewContext !== null && overviewReturn(window.location.search, runtime.configuration.sources)
    ? `?${new URLSearchParams({ overview: overviewContext })}` : "";
  const title = view === "activity" ? "Machine activity history" : view === "counter" ? "Raw counter inspection" : "Machine";
  return (
    <section aria-labelledby="route-title">
      <RouteContext current={title} navigate={navigate} />
      <h1 id="route-title">{title}</h1>
      {source === undefined
        ? <p role="alert">This machine is not configured for the dashboard.</p>
        : <>
          <nav aria-label="Machine views">
            <ApplicationLink href={routePath({ kind: "machineDetail", machineId: source.machineId }) + contextSearch} current={view === "status"} navigate={navigate}>Machine status</ApplicationLink>{" "}
            <ApplicationLink href={routePath({ kind: "machineActivity", machineId: source.machineId }) + contextSearch} current={view === "activity"} navigate={navigate}>Activity history</ApplicationLink>{" "}
            <ApplicationLink href={routePath({ kind: "machineCounter", machineId: source.machineId }) + contextSearch} current={view === "counter"} navigate={navigate}>Counter inspection</ApplicationLink>
          </nav>
          {view === "status" ? <ConfiguredMachineDetail source={source} runtime={runtime} />
            : <>
              <p>{source.displayName} · {source.groupName ?? 'Group not configured'}</p>
              {view === "activity"
                ? <MachineActivityReportPage machineId={source.machineId} timeoutMilliseconds={runtime.configuration.requestTimeoutMilliseconds} />
                : <MachineCounterReportPage machineId={source.machineId} timeoutMilliseconds={runtime.configuration.requestTimeoutMilliseconds} />}
            </>}
        </>}
    </section>
  );
}

function ConfiguredMachineDetail(props: {
  readonly source: DashboardApplicationRuntime["configuration"]["sources"][number];
  readonly runtime: DashboardApplicationRuntime;
}) {
  const currentState = useMachineCurrentState(props.source.machineId, props.runtime);
  return <MachineCurrentStatePage source={props.source} state={currentState.state} refresh={currentState.refresh} />;
}

interface DailyReportSelectionProps {
  readonly productionDay: string;
  readonly navigate: (href: string) => void;
  readonly runtime: DashboardApplicationRuntime;
}

function DailyReportSelection({ productionDay, navigate, runtime }: DailyReportSelectionProps) {
  const report = useDailyReport(productionDay, runtime);

  return (
    <section aria-labelledby="route-title">
      <RouteContext current="Daily report" navigate={navigate} />
      <h1 id="route-title">Daily report</h1>
      <ProductionReportNavigation productionDay={productionDay} navigate={navigate} current="daily" />
      <DailyReportPage
        productionDay={productionDay}
        state={report.state}
        refresh={report.refresh}
      />
    </section>
  );
}

interface ShiftPerformanceVerticalProps {
  readonly productionDay: string;
  readonly runtime: DashboardApplicationRuntime;
}

function ShiftPerformanceVertical({ productionDay, runtime }: ShiftPerformanceVerticalProps) {
  const overview = useShiftPerformanceOverview(productionDay, runtime);
  return <ShiftPerformancePage state={overview.state} refresh={overview.refresh} />;
}

interface ProductionDayOverviewVerticalProps {
  readonly productionDay: string;
  readonly runtime: DashboardApplicationRuntime;
  readonly onProductionDayChange: (day: string) => void;
}

function ProductionDayOverviewVertical({
  productionDay,
  runtime,
  onProductionDayChange,
}: ProductionDayOverviewVerticalProps) {
  const [line, setLine] = useState("");
  const [machine, setMachine] = useState("");
  const scope = useMemo(() => productionDayScope(runtime.configuration.sources, line, machine),
    [runtime.configuration.sources, line, machine]);
  const scopedRuntime = useMemo(() => ({ ...runtime, configuration: { ...runtime.configuration, sources: scope.sources } }), [runtime, scope]);
  return <>
    <ProductionReportFilters className="production-day-overview-controls" label="Production day report filters">
      <label>Production line <select value={scope.line} onChange={event => { setLine(event.currentTarget.value); setMachine(""); }}>
        <option value="">All production lines</option>
        {scope.lines.map(option => <option key={option.id} value={option.id}>{option.label}</option>)}
      </select></label>
      <label>Machine <select value={scope.machine} onChange={event => setMachine(event.currentTarget.value)}>
        <option value="">All machines</option>
        {scope.machines.map(option => <option key={option.id} value={option.id}>{option.label}</option>)}
      </select></label>
    </ProductionReportFilters>
    <ScopedProductionDayOverview key={JSON.stringify([productionDay, scope.line, scope.machine])}
      productionDay={productionDay} runtime={scopedRuntime} onProductionDayChange={onProductionDayChange} />
  </>;
}

function ScopedProductionDayOverview({ productionDay, runtime, onProductionDayChange }: ProductionDayOverviewVerticalProps) {
  const overview = useProductionDayOverview(productionDay, runtime);

  return (
    <>
      <ProductionDayOverviewSurface
        productionDay={productionDay}
        overview={overview}
        onProductionDayChange={onProductionDayChange}
        qualification={<ProductionDayShiftQualification productionDay={productionDay} sources={runtime.configuration.sources} />}
      />
    </>
  );
}

interface RouteContextProps {
  readonly current: string;
  readonly navigate: (href: string) => void;
}

function RouteContext({ current, navigate }: RouteContextProps) {
  return <nav aria-label="Breadcrumb"><ApplicationLink href="/" navigate={navigate}>Production days</ApplicationLink><span aria-current="page">{current}</span></nav>;
}
