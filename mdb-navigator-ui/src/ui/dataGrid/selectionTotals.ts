// The totals of the selected cells, for the status bar. Pure functions, so they are unit tested.
//
// Numbers are added as BigInt and never with JavaScript's +: bigint and numeric arrive as text because a double can't
// hold them, and 0.1 + 0.2 must give 0.3.

import { CellValue } from '../../models/databaseCommand/result/cellValue';
import { DbTypeCategory } from '../../models/databaseCommand/result/dbTypeCategory';
import { cellToText } from './formatCell';
import { compareValues } from './rowView';
import type { SelectionRange, SelectionSize } from './selection';

// Up to here sum and average are worked out by themselves when the selection rests; more would make dragging stutter.
export const AUTO_TOTALS_MAX_CELLS = 200_000;
// And up to here on a click.
export const TOTALS_MAX_CELLS = 2_000_000;

export interface TotalsInput {
  range: SelectionRange;
  // All the grid's columns: the range's left and right are indexes into them.
  columns: { category: DbTypeCategory; typeName: string }[];
  // The displayed row at an index, so the totals follow the grid's sort and filter.
  getRow: (index: number) => CellValue[];
}

// Display texts; null where there is nothing to show (no numbers).
export interface QuickTotals {
  sum: string | null;
  average: string | null;
}

export interface FullTotals extends QuickTotals {
  count: number;
  distinct: number;
  nulls: number;
  minimum: string | null;
  maximum: string | null;
  median: string | null;
}

// What the grid's selection is to the status bar.
export interface SelectionInfo {
  size: SelectionSize;
  // null: not worked out yet, or too many cells to do it without being asked.
  quick: QuickTotals | null;
  // Works everything out; called on a click only.
  full: () => FullTotals;
}

// A number taken apart: its value is digits / 10^scale.
interface Decimal {
  digits: bigint;
  scale: number;
}

// An optional sign, digits, an optional fraction and an optional exponent (JavaScript writes 1e-7 and 1e+21 for a
// float). Four digits of exponent are more than any database has; without a limit a text could ask for a huge BigInt.
const NUMBER = /^([+-]?)(\d*)(?:\.(\d*))?(?:[eE]([+-]?\d{1,4}))?$/;

const POWERS: bigint[] = [];

// 10^n. The small ones are kept: they are wanted again for nearly every cell of a column with mixed scales.
function tenTo(n: number): bigint {
  return n < 64 ? (POWERS[n] ??= 10n ** BigInt(n)) : 10n ** BigInt(n);
}

// A Decimal; a number for NaN and the infinities, which the providers write as these words; null for anything else.
function readNumber(text: string): Decimal | number | null {
  const match = NUMBER.exec(text);
  if (!match) {
    return text === 'NaN' || text === 'Infinity' || text === '-Infinity' ? Number(text) : null;
  }
  const fraction = match[3] ?? '';
  if (match[2] === '' && fraction === '') {
    return null;
  }
  const magnitude = BigInt(match[2] + fraction);
  const digits = match[1] === '-' ? -magnitude : magnitude;
  const scale = fraction.length - Number(match[4] ?? 0);
  return scale >= 0 ? { digits, scale } : { digits: digits * tenTo(-scale), scale: 0 };
}

function plainText({ digits, scale }: Decimal): string {
  const negative = digits < 0n;
  let text = (negative ? -digits : digits).toString();
  if (scale > 0) {
    text = text.padStart(scale + 1, '0');
    text = `${text.slice(0, -scale)}.${text.slice(-scale)}`;
  }
  return negative ? `-${text}` : text;
}

function withoutEndZeros(text: string): string {
  return text.includes('.') ? text.replace(/\.?0+$/, '') : text;
}

// A plain number as shown: thousands separated, as the other counts in the UI, and the digits after the point as they
// are. A very long one is given as a double would write it, which is short.
function shown(text: string): string {
  if (text.length > 40) {
    return Number(text).toString();
  }
  const [integer, fraction] = text.split('.');
  const grouped = integer.replace(/\B(?=(\d{3})+(?!\d))/g, ',');
  return fraction === undefined ? grouped : `${grouped}.${fraction}`;
}

// A number cell's text as shown.
function shownNumber(text: string): string {
  const value = readNumber(text);
  return value === null || typeof value === 'number' ? text : shown(plainText(value));
}

interface Sum extends Decimal {
  count: number;
  // The NaNs and infinities added up by themselves: where there is one, it decides the sum, whatever the rest is.
  notFinite: number | null;
  // A float with a fraction is among the numbers, so what is worked out from them is rounded (resultText).
  hasFloats: boolean;
}

function emptySum(): Sum {
  return { digits: 0n, scale: 0, count: 0, notFinite: null, hasFloats: false };
}

// value is what readNumber made of the cell.
function addToSum(sum: Sum, value: Decimal | number, cell: CellValue) {
  sum.count++;
  // Only a float arrives as a JavaScript number with a fraction: numeric and bigint come as text, and are exact.
  if (typeof cell === 'number' && Number.isFinite(cell) && !Number.isInteger(cell)) {
    sum.hasFloats = true;
  }
  if (typeof value === 'number') {
    sum.notFinite = (sum.notFinite ?? 0) + value;
    return;
  }
  // The sum has the largest scale seen.
  if (value.scale > sum.scale) {
    sum.digits *= tenTo(value.scale - sum.scale);
    sum.scale = value.scale;
  }
  sum.digits += value.scale === sum.scale ? value.digits : value.digits * tenTo(sum.scale - value.scale);
}

// A result of the arithmetic (a sum, an average, half of two values) as shown. With floats among the numbers it is cut to
// the 15 significant digits that a float holds for certain: the further ones say more than is known.
function resultText(exact: string, hasFloats: boolean): string {
  if (!hasFloats) {
    return shown(exact);
  }
  const rounded = Number(Number(exact).toPrecision(15));
  // A double writes a very small or large number with an exponent, which is written out again here.
  const value = readNumber(String(rounded));
  return value === null || typeof value === 'number' ? String(rounded) : shown(withoutEndZeros(plainText(value)));
}

function sumAndAverage(sum: Sum): QuickTotals {
  if (sum.count === 0) {
    return { sum: null, average: null };
  }
  if (sum.notFinite !== null) {
    return { sum: String(sum.notFinite), average: String(sum.notFinite) };
  }
  // The average has 4 decimals more than the sum, rounded half away from zero: the magnitude is divided, with half of
  // the divisor added first, and gets its sign back.
  const count = BigInt(sum.count);
  const magnitude = (sum.digits < 0n ? -sum.digits : sum.digits) * tenTo(4);
  const rounded = (magnitude * 2n + count) / (count * 2n);
  const average = { digits: sum.digits < 0n ? -rounded : rounded, scale: sum.scale + 4 };
  return {
    sum: resultText(plainText(sum), sum.hasFloats),
    average: resultText(withoutEndZeros(plainText(average)), sum.hasFloats),
  };
}

// Order of two number cells. Their doubles decide, and the slower exact comparison only where those can't (ties, NaN).
function compareNumberCells(a: number, aText: string, b: number, bText: string): number {
  if (a < b) {
    return -1;
  }
  if (a > b) {
    return 1;
  }
  return aText === bText ? 0 : compareValues(aText, bText, 'Number');
}

// The text of the value at a place in the sorted order. Sorting a typed array of doubles is far quicker than comparing
// the cells (a million of them would freeze the page); only the cells with the same double as the wanted one are then
// put in their exact order.
function textAt(place: number, sorted: Float64Array, numbers: number[], texts: string[]): string {
  const wanted = sorted[place];
  let first = place;
  while (first > 0 && Object.is(sorted[first - 1], wanted)) {
    first--;
  }
  const tied = texts.filter((_, index) => Object.is(numbers[index], wanted));
  tied.sort((a, b) => (a === b ? 0 : compareValues(a, b, 'Number')));
  return tied[place - first];
}

// numbers[i] is the double of texts[i]. One cell's own value is shown as the cell has it, floats or not.
function medianOf(numbers: number[], texts: string[], hasFloats: boolean): string | null {
  const count = numbers.length;
  if (count === 0) {
    return null;
  }
  // A typed array sorts by value, NaN last, as compareValues does.
  const sorted = Float64Array.from(numbers).sort();
  const upper = textAt(Math.floor(count / 2), sorted, numbers, texts);
  if (count % 2 === 1) {
    return shownNumber(upper);
  }
  const lower = textAt(count / 2 - 1, sorted, numbers, texts);
  const a = readNumber(lower);
  const b = readNumber(upper);
  if (a === null || b === null || typeof a === 'number' || typeof b === 'number') {
    return String((Number(lower) + Number(upper)) / 2);
  }
  // Exactly half of the two: times 5, with one decimal more.
  const scale = Math.max(a.scale, b.scale);
  const total = a.digits * tenTo(scale - a.scale) + b.digits * tenTo(scale - b.scale);
  return resultText(withoutEndZeros(plainText({ digits: total * 5n, scale: scale + 1 })), hasFloats);
}

export function quickTotals({ range, columns, getRow }: TotalsInput): QuickTotals {
  const numberColumns: number[] = [];
  for (let column = range.left; column <= range.right; column++) {
    if (columns[column].category === 'Number') {
      numberColumns.push(column);
    }
  }

  const sum = emptySum();
  if (numberColumns.length > 0) {
    for (let index = range.top; index <= range.bottom; index++) {
      const row = getRow(index);
      for (const column of numberColumns) {
        const value = row[column];
        if (value !== null && value !== undefined) {
          const number = readNumber(cellToText(value));
          if (number !== null) {
            addToSum(sum, number, value);
          }
        }
      }
    }
  }
  return sumAndAverage(sum);
}

export function fullTotals({ range, columns, getRow }: TotalsInput): FullTotals {
  const selected = columns.slice(range.left, range.right + 1);
  // Dates and times have an earliest and a latest only when they are all of one type.
  const oneDateType = selected.every(c => c.category === 'DateTime' && c.typeName === selected[0].typeName);

  let count = 0;
  let nulls = 0;
  const different = new Set<string>();
  const sum = emptySum();
  // The number cells for the median: the doubles are worked out once.
  const numbers: number[] = [];
  const texts: string[] = [];
  let smallest = 0;
  let largest = 0;
  // The minimum and maximum so far, of the number cells or of the dates.
  let minimum: string | null = null;
  let maximum: string | null = null;

  for (let index = range.top; index <= range.bottom; index++) {
    const row = getRow(index);
    for (let column = range.left; column <= range.right; column++) {
      // undefined: a row with fewer values than there are columns, shown as NULL too.
      const value = row[column];
      if (value === null || value === undefined) {
        nulls++;
        continue;
      }
      const text = cellToText(value);
      count++;
      different.add(text);

      if (columns[column].category === 'Number') {
        const read = readNumber(text);
        // Anything else in a number column is left out of the numbers (MongoDB can mix types in one).
        if (read !== null) {
          addToSum(sum, read, value);
          const number = Number(text);
          numbers.push(number);
          texts.push(text);
          if (minimum === null || compareNumberCells(number, text, smallest, minimum) < 0) {
            minimum = text;
            smallest = number;
          }
          if (maximum === null || compareNumberCells(number, text, largest, maximum) > 0) {
            maximum = text;
            largest = number;
          }
        }
      } else if (oneDateType) {
        if (minimum === null || compareValues(text, minimum, 'DateTime') < 0) {
          minimum = text;
        }
        if (maximum === null || compareValues(text, maximum, 'DateTime') > 0) {
          maximum = text;
        }
      }
    }
  }

  // Dates are shown as the text in the cell, numbers like the other numbers here.
  const display = (text: string | null) => (text === null || oneDateType ? text : shownNumber(text));
  return {
    ...sumAndAverage(sum),
    count,
    distinct: different.size,
    nulls,
    minimum: display(minimum),
    maximum: display(maximum),
    median: medianOf(numbers, texts, sum.hasFloats),
  };
}
