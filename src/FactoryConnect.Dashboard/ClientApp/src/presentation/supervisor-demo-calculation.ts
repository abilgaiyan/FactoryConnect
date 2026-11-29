export function calculateDemoPerformance(availability: number | null, quality: number | null,
  apt: unknown, pot: unknown, ideal: unknown) {
      const validTime = typeof apt === "number" && typeof pot === "number" &&
        Number.isFinite(apt) && Number.isFinite(pot) && apt >= 0 && pot > 0 && apt <= pot &&
        availability !== null && Math.abs(apt / pot - availability) <= 0.00000001;
      const candidate = validTime && apt > 0 && typeof ideal === "number" &&
        Number.isFinite(ideal) && ideal >= 0 ? ideal / apt : null;
      const performance = candidate !== null && Number.isFinite(candidate) ? candidate : null;
      const product = availability !== null && performance !== null && quality !== null
        ? availability * performance * quality : null;
      const oee = product !== null && Number.isFinite(product) && product <= 1 ? product : null;
  return { performance, oee };
}
