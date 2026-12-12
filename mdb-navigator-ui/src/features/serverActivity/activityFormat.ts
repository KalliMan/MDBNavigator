import type { ServerSession } from '../../models/activity/serverActivity';

const BYTE_UNITS = ['kB', 'MB', 'GB', 'TB', 'PB'];

// 0 B, 512 B, 1.50 kB, 23.4 MB, 1.20 GB: binary steps of 1024, three significant digits from kB up.
export function bytesText(bytes: number): string {
  if (bytes < 1024) {
    return `${bytes} B`;
  }
  let value = bytes / 1024;
  let unit = 0;
  // 1023.6 kB would print as "1024 kB": it is shown as the next unit instead.
  while (value >= 1023.5 && unit < BYTE_UNITS.length - 1) {
    value /= 1024;
    unit += 1;
  }
  // toPrecision(3) turns 100 and up into exponent form (1.00e+2), so those print as whole numbers.
  const digits = value >= 100 ? value.toFixed(0) : value.toPrecision(3);
  return `${digits} ${BYTE_UNITS[unit]}`;
}

// 4 s, 2 min 5 s, 3 h 12 min, 2 d 4 h; '' for null. The smaller part is left out when it is zero (2 min, not 2 min 0 s).
export function durationText(seconds: number | null): string {
  if (seconds === null) {
    return '';
  }
  const total = Math.max(0, Math.floor(seconds));
  const parts = (big: number, bigUnit: string, rest: number, smallUnit: string) =>
    rest === 0 ? `${big} ${bigUnit}` : `${big} ${bigUnit} ${rest} ${smallUnit}`;
  if (total < 60) {
    return `${total} s`;
  }
  if (total < 3600) {
    return parts(Math.floor(total / 60), 'min', total % 60, 's');
  }
  if (total < 86400) {
    return parts(Math.floor(total / 3600), 'h', Math.floor((total % 3600) / 60), 'min');
  }
  return parts(Math.floor(total / 86400), 'd', Math.floor((total % 86400) / 3600), 'h');
}

// 1,234,567 with the browser's grouping; '—' for null.
export function countText(value: number | null): string {
  return value === null ? '—' : value.toLocaleString();
}

// The sessions that block someone: the pids that appear in another session's blockedBy.
export function blockingPids(sessions: ServerSession[]): Set<number> {
  const pids = new Set<number>();
  for (const session of sessions) {
    for (const pid of session.blockedBy) {
      pids.add(pid);
    }
  }
  return pids;
}
