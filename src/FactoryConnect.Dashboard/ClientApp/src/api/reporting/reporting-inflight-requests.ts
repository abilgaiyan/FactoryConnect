import { ReportingCancellationFailure } from "./reporting-transport-failures.ts";

interface InFlight<T> {
  controller: AbortController;
  promise: Promise<T>;
  consumers: number;
  settled: boolean;
}

// Own one instance per authorized client lifetime. Keys must encode the exact
// request and freshness generation. Share decoded values, not Response bodies.
export function createReportingInFlightRequests<T>() {
  const entries = new Map<string, InFlight<T>>();

  function remove(key: string, entry: InFlight<T>): void {
    if (entries.get(key) === entry) entries.delete(key);
  }

  return {
    run(key: string, start: (signal: AbortSignal) => Promise<T>, signal?: AbortSignal): Promise<T> {
      if (signal?.aborted) return Promise.reject(new ReportingCancellationFailure(signal.reason));
      let existing = entries.get(key);
      if (existing === undefined) {
        const controller = new AbortController();
        const entry: InFlight<T> = {
          controller,
          consumers: 0,
          settled: false,
          promise: Promise.resolve().then(() => {
            if (controller.signal.aborted) throw new ReportingCancellationFailure(controller.signal.reason);
            return start(controller.signal);
          }).finally(() => {
            entry.settled = true;
            remove(key, entry);
          }),
        };
        entries.set(key, entry);
        existing = entry;
      }
      const entry = existing;
      entry.consumers++;
      return new Promise<T>((resolve, reject) => {
        let finished = false;
        const release = (): boolean => {
          if (finished) return false;
          finished = true;
          signal?.removeEventListener("abort", onAbort);
          entry.consumers--;
          if (entry.consumers === 0 && !entry.settled) {
            remove(key, entry);
            entry.controller.abort(new ReportingCancellationFailure(signal?.reason));
          }
          return true;
        };
        const onAbort = (): void => {
          if (release()) reject(new ReportingCancellationFailure(signal?.reason));
        };
        entry.promise.then(
          value => { if (release()) resolve(value); },
          error => { if (release()) reject(error); },
        );
        signal?.addEventListener("abort", onAbort, { once: true });
        if (signal?.aborted) onAbort();
      });
    },
  };
}
