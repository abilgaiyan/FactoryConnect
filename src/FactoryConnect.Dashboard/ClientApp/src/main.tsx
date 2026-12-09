import { StrictMode, useEffect, useState } from "react";
import { createRoot } from "react-dom/client";

import { App } from "./App.tsx";
import { SessionGate } from "./presentation/SessionGate.tsx";
import { createDashboardApplicationRuntime, type DashboardApplicationRuntime } from "./application/application-runtime.ts";
import "./presentation/dashboard.css";
import "./presentation/daily-report.css";
import "./presentation/fleet-range.css";

const rootElement = document.getElementById("root");
if (rootElement === null) {
  throw new Error("Dashboard root element was not found.");
}

function ScopedDashboard() {
  const [runtime, setRuntime] = useState<DashboardApplicationRuntime | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetch("/api/auth/v1/visible-machines", { cache: "no-store", signal: controller.signal });
        if (!response.ok) throw new Error("Machine visibility unavailable.");
        const scope = await response.json() as { enforced: boolean; machineIds: string[] };
        if (typeof scope.enforced !== "boolean" || !Array.isArray(scope.machineIds) || !scope.machineIds.every(id => typeof id === "string"))
          throw new Error("Invalid machine visibility response.");
        const full = await createDashboardApplicationRuntime(window.location.origin);
        const ids = new Set(scope.machineIds.map(id => id.toLowerCase()));
        const configuration = scope.enforced ? {
          ...full.configuration,
          sources: full.configuration.sources.filter(source => ids.has(source.machineId.toLowerCase())),
          ...(full.configuration.machineProfiles === undefined ? {} : {
            machineProfiles: full.configuration.machineProfiles.filter(profile => ids.has(profile.machineId.toLowerCase())),
          }),
        } : full.configuration;
        if (!controller.signal.aborted) setRuntime({ ...full, configuration });
      } catch {
        if (!controller.signal.aborted) setError("Unable to load authorized machine configuration. Refresh to retry.");
      }
    })();
    return () => controller.abort();
  }, []);
  if (error) return <p role="alert">{error}</p>;
  if (!runtime) return <p role="status">Loading machine configuration…</p>;
  return <App runtime={runtime} />;
}
createRoot(rootElement).render(<StrictMode><SessionGate><ScopedDashboard /></SessionGate></StrictMode>);
