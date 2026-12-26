// Excel has no date type: a date is a number of days, and only the cell's number format says that it is one.

export type DateKind = 'date' | 'dateTime' | 'time';

// The built-in formats, which a workbook names by id without writing their code. 27–36 and 50–58 are the East Asian dates.
const BUILT_IN_DATES = new Set([14, 15, 16, 17, 27, 28, 29, 30, 31, 34, 35, 36, 50, 51, 52, 53, 54, 55, 56, 57, 58]);
const BUILT_IN_TIMES = new Set([18, 19, 20, 21, 32, 33, 45, 46, 47]);
const BUILT_IN_DATE_TIME = 22;

const DAY_MS = 86_400_000;

// The first section of a format code (the one of positive numbers) without what is only shown as it is: quoted text,
// escaped characters, and the "_x" and "*x" pairs for spacing.
function firstSection(code: string): string {
  let section = '';
  for (let i = 0; i < code.length; i++) {
    const c = code[i];
    if (c === '"') {
      const end = code.indexOf('"', i + 1);
      i = end === -1 ? code.length : end;
    } else if (c === '\\' || c === '_' || c === '*') {
      i++;
    } else if (c === ';') {
      break;
    } else {
      section += c;
    }
  }
  return section;
}

// Whether a number format shows a date or time, and which. null: a plain number.
export function dateKindOfFormat(formatId: number, formatCode: string | null): DateKind | null {
  if (formatCode === null) {
    if (BUILT_IN_DATES.has(formatId)) {
      return 'date';
    }
    if (BUILT_IN_TIMES.has(formatId)) {
      return 'time';
    }
    return formatId === BUILT_IN_DATE_TIME ? 'dateTime' : null;
  }

  const section = firstSection(formatCode);
  // [h], [mm] and [ss] count elapsed time. Every other bracket is a colour, a locale or a condition.
  const isElapsed = /\[(?:hh?|mm?|ss?)\]/i.test(section);
  const rest = section.replace(/\[[^\]]*\]/g, '');
  if (/general/i.test(rest)) {
    return null;
  }
  const isTime = isElapsed || /[hs]|am\/pm|a\/p/i.test(rest);
  // "m" is a month unless the format shows a time, where it is the minutes.
  const isDate = /[dy]/i.test(rest) || (!isTime && /m/i.test(rest));
  if (isDate) {
    return isTime ? 'dateTime' : 'date';
  }
  return isTime ? 'time' : null;
}

function pad(value: number, length = 2): string {
  return String(value).padStart(length, '0');
}

// "HH:mm:ss", with ".fff" when there are milliseconds. The hours are not wrapped at 24.
function timeText(milliseconds: number): string {
  const seconds = Math.floor(milliseconds / 1000);
  const fraction = milliseconds % 1000;
  return `${pad(Math.floor(seconds / 3600))}:${pad(Math.floor(seconds / 60) % 60)}:${pad(seconds % 60)}`
    + (fraction === 0 ? '' : `.${pad(fraction, 3)}`);
}

// The text of a serial date. null when it is outside 0001-01-01..9999-12-31 or negative (the caller writes the number then).
export function serialToText(serial: number, kind: DateKind, date1904: boolean): string | null {
  if (!(serial >= 0)) {
    return null;
  }
  // Rounded before the day is taken, so a time a hair under midnight becomes the next day.
  const milliseconds = Math.round(serial * DAY_MS);
  const day = Math.floor(milliseconds / DAY_MS);
  const time = milliseconds - day * DAY_MS;

  // UTC arithmetic only: the computer's time zone has no say in what the sheet shows.
  let date: number;
  if (date1904) {
    date = Date.UTC(1904, 0, 1) + day * DAY_MS;
  } else if (day > 60) {
    date = Date.UTC(1899, 11, 30) + day * DAY_MS;
  } else {
    // Excel counts a 29 February 1900 (serial 60) that never was; it is written as the 28th.
    date = Date.UTC(1899, 11, 31) + Math.min(day, 59) * DAY_MS;
  }
  const at = new Date(date);
  if (!(at.getUTCFullYear() <= 9999)) {
    return null;
  }

  if (kind === 'time') {
    return timeText(milliseconds);
  }
  const dateText = at.toISOString().slice(0, 10);
  return kind === 'date' ? dateText : `${dateText} ${timeText(time)}`;
}
