// A piece of a line in one colour: Monaco's class for it, and how many characters it covers.
export interface ColouredPart {
  className: string;
  length: number;
}

export interface TextPart {
  className: string;
  text: string;
}

// Monaco's colours put onto the text itself. Monaco draws blanks and tabs as other characters, so only the lengths are taken from its
// answer: what is shown, selected and copied stays the text. null when the two don't fit; then the text is shown without colours.
export function highlightedLines(text: string, coloured: ColouredPart[][]): TextPart[][] | null {
  const lines = linesOf(text);
  if (lines.length !== coloured.length) {
    return null;
  }
  const result: TextPart[][] = [];
  for (const [i, line] of lines.entries()) {
    let from = 0;
    const parts = coloured[i].map(({ className, length }) => ({ className, text: line.slice(from, from += length) }));
    if (from !== line.length) {
      return null;
    }
    result.push(parts);
  }
  return result;
}

export function linesOf(text: string): string[] {
  return text.split(/\r\n|\r|\n/);
}

// What Monaco is given to colour: a tab would become several blanks, and the lengths wouldn't fit any more.
export function textToColour(text: string): string {
  return linesOf(text).join('\n').replace(/\t/g, ' ');
}
