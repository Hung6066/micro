const UNITS: ReadonlyArray<[Intl.RelativeTimeFormatUnit, number]> = [
  ["year", 365 * 86_400],
  ["month", 30 * 86_400],
  ["week", 7 * 86_400],
  ["day", 86_400],
  ["hour", 3_600],
  ["minute", 60],
];

/** "5 phút trước" / "5 minutes ago" via Intl.RelativeTimeFormat; null for a missing or invalid date. */
export function formatRelativeTime(
  value: string | Date | null | undefined,
  locale: string,
  now: Date = new Date(),
): string | null {
  if (!value) return null;
  const time = value instanceof Date ? value.getTime() : new Date(value).getTime();
  if (Number.isNaN(time)) return null;
  const seconds = Math.round((time - now.getTime()) / 1000);
  const format = new Intl.RelativeTimeFormat(locale, { numeric: "auto" });
  for (const [unit, size] of UNITS) {
    if (Math.abs(seconds) >= size) return format.format(Math.trunc(seconds / size), unit);
  }
  return format.format(0, "second");
}

/** mm:ss until `expiresAt` (00:00 once passed). */
export function formatCountdown(expiresAt: string | Date, now: Date = new Date()): string {
  const target = expiresAt instanceof Date ? expiresAt.getTime() : new Date(expiresAt).getTime();
  const remaining = Math.max(0, Math.ceil((target - now.getTime()) / 1000));
  const minutes = Math.floor(remaining / 60);
  const seconds = remaining % 60;
  return `${String(minutes).padStart(2, "0")}:${String(seconds).padStart(2, "0")}`;
}
