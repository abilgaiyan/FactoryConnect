import { useEffect, useRef } from "react";

export interface ReportAutoLoad {
  autoStart?: boolean;
  onAutoSettled?: () => void;
}

export function useReportAutoLoad(autoStart: boolean | undefined, eligible: boolean,
  attempt: number, settled: boolean, start: () => void, onSettled?: () => void) {
  const started = useRef(false);
  useEffect(() => {
    if (!autoStart) return;
    if (!eligible || settled) { onSettled?.(); return; }
    if (!started.current && !attempt) { started.current = true; start(); }
  }, [autoStart, eligible, attempt, settled, start, onSettled]);
}
