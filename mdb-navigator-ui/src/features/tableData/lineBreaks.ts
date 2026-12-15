// A textarea turns every line break of its text into LF. A value that had CR LF (usual for text from Windows) would then come back
// with other line breaks than the user was shown: another value, in places nobody touched. So the dialog puts them back.

// The line break a value uses. With more than one kind they can't be put back one by one, so all become CR LF, and the
// dialog says so (mixed). A value without any gets LF, as it is typed.
export function lineBreakOf(value: string | null): { lineBreak: string; mixed: boolean } {
  const kinds = [...new Set(value?.match(/\r\n|\r|\n/g) ?? [])];
  return kinds.length > 1 ? { lineBreak: '\r\n', mixed: true } : { lineBreak: kinds[0] ?? '\n', mixed: false };
}

// text: from a textarea, so its line breaks are LF.
export function withLineBreak(text: string, lineBreak: string): string {
  return text.replace(/\n/g, () => lineBreak);
}
