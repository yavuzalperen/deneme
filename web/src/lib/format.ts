import dayjs from "dayjs";

/** The API returns UTC timestamps without a zone suffix. */
export function utc(d?: string | null) {
  if (!d) return null;
  return dayjs(/[zZ]|[+-]\d\d:\d\d$/.test(d) ? d : d + "Z");
}

export function fmtTime(d?: string | null): string {
  const v = utc(d);
  return v ? v.format("DD.MM.YYYY HH:mm:ss") : "";
}

export function fmtBytes(n?: number | null): string {
  if (n == null) return "";
  if (n < 1024) return `${n} B`;
  if (n < 1048576) return `${(n / 1024).toFixed(1)} KB`;
  if (n < 1073741824) return `${(n / 1048576).toFixed(1)} MB`;
  return `${(n / 1073741824).toFixed(2)} GB`;
}

export function isLocked(lockoutUntil?: string | null): boolean {
  const v = utc(lockoutUntil);
  return !!v && v.isAfter(dayjs());
}
