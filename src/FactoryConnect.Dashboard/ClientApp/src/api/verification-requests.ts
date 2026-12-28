const route = "/api/admin/v1/verification/requests";
const guid = /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i;
const states = ["Queued", "Running", "CancellationRequested", "Cancelled", "Completed", "Failed"] as const;
type ExecutionState = typeof states[number];
export type VerificationMode = "PendingOnly" | "Reverify";
export type VerificationTarget = {
  machineId: string;
  resultId?: string | null;
  historicalVerificationContract?: string | null;
  historicalVerificationStatus?: string | null;
};
export type VerificationProgress = Readonly<{
  requestId: string;
  executionState: ExecutionState;
  eventNumber: number;
}>;

function id(value: string) {
  if (typeof value !== "string" || !guid.test(value) || value === "00000000-0000-0000-0000-000000000000")
    throw new Error("Invalid identifier.");
  return value.toLowerCase();
}

export class VerificationRequestError extends Error {
  readonly status: number;
  constructor(status: number) {
    super("Verification request failed.");
    this.status = status;
  }
}

async function send(path: string, requestId: string, signal: AbortSignal, intent?: string, body?: string) {
  signal.throwIfAborted();
  const response = await fetch(path, {
    credentials: "same-origin", cache: "no-store", redirect: "error", signal,
    method: intent ? "POST" : "GET",
    headers: { ...(intent && { "X-FC-Request": intent }), ...(body && { "Content-Type": "application/json" }) },
    ...(body && { body }),
  });
  signal.throwIfAborted();
  if (!response.ok) throw new VerificationRequestError(response.status);
  const value: unknown = await response.json();
  signal.throwIfAborted();
  if (!value || typeof value !== "object" || !("requestId" in value) || value.requestId !== requestId)
    throw new Error("Unexpected request identity.");
  return { status: response.status, value };
}

// One instance per confirmed action and session. A lost response must never mint a new ID.
export function prepareVerification(target: VerificationTarget, mode: VerificationMode, session: AbortSignal) {
  session.throwIfAborted();
  const machineId = id(target.machineId);
  const { resultId, historicalVerificationContract, historicalVerificationStatus } = target;
  if (typeof resultId !== "string" || !/^[a-f0-9]{64}$/i.test(resultId) ||
      historicalVerificationContract !== "historical/archive-result/1" ||
      (historicalVerificationStatus !== "Pending" && historicalVerificationStatus !== "Verified") ||
      (mode !== "PendingOnly" && mode !== "Reverify"))
    throw new Error("An exact historical result is required.");
  const requestId = id(crypto.randomUUID());
  const body = JSON.stringify({ requestId, machineId, resultId, historicalVerificationContract, mode });
  let pending: Promise<boolean> | undefined;
  async function submit() {
    const { status, value } = await send(route, requestId, session, "request-verification", body);
    if ((status !== 200 && status !== 202) || !("created" in value) || value.created !== (status === 202))
      throw new Error("Unexpected submission receipt.");
    return value.created;
  }
  return Object.freeze({ requestId, submit() {
    session.throwIfAborted();
    return pending ??= submit().catch(error => { pending = undefined; throw error; });
  } });
}

async function progress(key: string, signal: AbortSignal, cancel: boolean): Promise<VerificationProgress> {
  const requestId = id(key);
  const { status, value } = await send(route + "/" + requestId + (cancel ? "/cancel" : ""),
    requestId, signal, cancel ? "cancel-verification" : undefined);
  if (status !== 200 || !("executionState" in value) || !("eventNumber" in value))
    throw new Error("Invalid progress response.");
  const executionState = states.find(state => state === value.executionState);
  const eventNumber = value.eventNumber;
  if (!executionState || typeof eventNumber !== "number" || !Number.isSafeInteger(eventNumber) ||
      eventNumber < 0 || eventNumber > 2147483647 || (executionState === "Queued") !== (eventNumber === 0) ||
      (cancel && (executionState === "Queued" || executionState === "Running")))
    throw new Error("Invalid execution state.");
  return { requestId, executionState, eventNumber };
}

export const readVerificationProgress = (key: string, signal: AbortSignal) => progress(key, signal, false);
export const cancelVerification = (key: string, signal: AbortSignal) => progress(key, signal, true);
