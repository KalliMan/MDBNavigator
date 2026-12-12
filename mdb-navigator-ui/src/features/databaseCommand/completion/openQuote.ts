export interface OpenQuoteRange {
  // Monaco columns, 1-based: from the opening quote to where the replaced text ends.
  startColumn: number;
  endColumn: number;
}

// Whether the cursor stands inside a quoted name that is still open (`"Mi|`, or `"Mi|"` once the editor has closed
// the quote by itself), and which text a completion has to replace then: from the opening quote to the cursor, or one
// column further over the auto-closed quote. A quote count decides, not "the character before the word": a doubled
// quote inside a name (`""`) keeps the count right, and a quoted name with a space in it (`"Mixed C|`) still counts.
export function openQuoteRange(line: string, cursorColumn: number): OpenQuoteRange | null {
  const before = line.slice(0, cursorColumn - 1);
  const quotes = before.split('"').length - 1;
  if (quotes % 2 === 0) {
    return null;
  }
  return {
    startColumn: before.lastIndexOf('"') + 1,
    endColumn: line.charAt(cursorColumn - 1) === '"' ? cursorColumn + 1 : cursorColumn,
  };
}
