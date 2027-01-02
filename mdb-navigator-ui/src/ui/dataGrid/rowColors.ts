// Rows colored by one column's value: which value gets which color. The colors themselves are tokens in index.css
// (--row-1 to --row-8), in both themes.
import { cellToText } from './formatCell';
import { CellValue } from '../../models/databaseCommand/result/cellValue';

export const ROW_COLOR_NAMES = ['Blue', 'Orange', 'Pink', 'Teal', 'Purple', 'Olive', 'Gray', 'Red'] as const;

// What the query tab remembers: by the column's name, so a new run finds it again. Colors are 0 to 7, null is "None".
export interface RowColorChoice {
  columnName: string;
  columnIndex: number;
  colors: ReadonlyMap<string, number | null>;
}

export interface ColoredValue {
  text: string;
  count: number;
  color: number | null;
}

export interface RowColoring {
  column: number;
  // In the legend: the values with a color, and those the user set to None. Most common first.
  legend: ColoredValue[];
  // The others, most common first.
  others: { text: string; count: number }[];
  colorOf: (value: CellValue | undefined) => number | null;
}

// The token of a colored row, and of its mark.
export function rowColor(color: number): string {
  return `var(--row-${color + 1})`;
}

export function rowMarkColor(color: number): string {
  return `var(--row-${color + 1}-mark)`;
}

// The column's values with how often each occurs, most common first. NULL isn't a value here.
export function countValues(rows: CellValue[][], column: number): { text: string; count: number }[] {
  const counts = new Map<string, number>();
  for (const row of rows) {
    const value = row[column];
    if (value === null || value === undefined) {
      continue;
    }
    const text = cellToText(value);
    counts.set(text, (counts.get(text) ?? 0) + 1);
  }
  // A Map keeps the order of first appearance and sort is stable, so equal counts stay in that order.
  return Array.from(counts, ([text, count]) => ({ text, count })).sort((a, b) => b.count - a.count);
}

// Where the chosen column is in this result: where it was when its name still fits, else the first column of that
// name; -1 when there is none.
export function findColoredColumn(columns: { name: string }[], choice: RowColorChoice): number {
  if (columns[choice.columnIndex]?.name === choice.columnName) {
    return choice.columnIndex;
  }
  return columns.findIndex(column => column.name === choice.columnName);
}

// values are those present, most common first. Those in known keep what they have. The others get the colors that no
// present value uses, until as many present values have an entry (a color, or None) as there are colors. The limit
// counts values, not free colors: otherwise setting one value to None, or giving it another's color, would free a
// color for the next value, and rows the user didn't touch would change.
// The result also keeps the entries of known whose values aren't here, for the run that brings them back.
export function assignColors(
  values: { text: string; count: number }[],
  known: ReadonlyMap<string, number | null>,
): Map<string, number | null> {
  const colors = new Map(known);
  const used = new Set<number>();
  let entries = 0;
  for (const { text } of values) {
    const color = known.get(text);
    if (color !== undefined) {
      entries++;
      if (color !== null) {
        used.add(color);
      }
    }
  }
  for (const { text } of values) {
    if (entries >= ROW_COLOR_NAMES.length) {
      break;
    }
    if (!known.has(text)) {
      // With fewer entries than colors, one is always free.
      const free = ROW_COLOR_NAMES.findIndex((_, color) => !used.has(color));
      colors.set(text, free);
      used.add(free);
      entries++;
    }
  }
  return colors;
}

// The color for a value the user adds to the legend: the first one not in use, else the one used by the fewest.
export function leastUsedColor(legend: { color: number | null }[]): number {
  const uses = ROW_COLOR_NAMES.map(() => 0);
  for (const { color } of legend) {
    if (color !== null) {
      uses[color]++;
    }
  }
  return uses.indexOf(Math.min(...uses));
}

// What to remember after a color was changed in the legend: what was stored before (values missing from this run
// included), then the legend's colors (a run can have given some that weren't stored yet), then the change.
export function changeColor(
  stored: ReadonlyMap<string, number | null>,
  legend: ColoredValue[],
  text: string,
  color: number | null,
): Map<string, number | null> {
  const colors = new Map(stored);
  for (const value of legend) {
    colors.set(value.text, value.color);
  }
  colors.set(text, color);
  return colors;
}

export function colorRows(
  rows: CellValue[][],
  column: number,
  known: ReadonlyMap<string, number | null>,
): RowColoring {
  const values = countValues(rows, column);
  const colors = assignColors(values, known);
  const legend: ColoredValue[] = [];
  const others: { text: string; count: number }[] = [];
  for (const value of values) {
    const color = colors.get(value.text);
    if (color === undefined) {
      others.push(value);
    } else {
      legend.push({ ...value, color });
    }
  }
  return {
    column,
    legend,
    others,
    colorOf: value => (value === null || value === undefined ? null : colors.get(cellToText(value)) ?? null),
  };
}
