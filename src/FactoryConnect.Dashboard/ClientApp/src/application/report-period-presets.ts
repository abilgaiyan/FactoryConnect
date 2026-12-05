export function reportPeriod(anchor: string, period: "week" | "month") {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(anchor)) throw new Error("Invalid reporting date");
  const day = new Date(anchor + "T00:00:00Z");
  if (!Number.isFinite(day.getTime()) || day.toISOString().slice(0,10) !== anchor)
    throw new Error("Invalid reporting date");
  const start = new Date(day), end = new Date(day);
  if (period === "week") {
    start.setUTCDate(day.getUTCDate() - (day.getUTCDay() + 6) % 7);
    end.setTime(start.getTime()); end.setUTCDate(start.getUTCDate() + 6);
  } else {
    start.setUTCDate(1);
    end.setUTCDate(1); end.setUTCMonth(end.getUTCMonth() + 1); end.setUTCDate(0);
  }
  return { from: start.toISOString().slice(0,10), through: end.toISOString().slice(0,10) };
}
