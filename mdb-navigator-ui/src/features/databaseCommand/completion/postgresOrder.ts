// The order of PostgreSQL's list where several objects have one name, so that Enter takes the one the typed name means.
import type { Suggestion } from './completionItems';
import { quoteIdentifier } from './sqlIdentifiers';

const isName = ({ kind }: Suggestion) => kind !== 'keyword' && kind !== 'schema';

// Monaco ranks by how well the letters match before it looks at sortText, and a letter in the very case that was typed counts
// more. PostgreSQL reads FILM and Film without quotes as film, so "Film" and "FILM_ACTOR" must not win by their capitals
// where there is a film: the letters they share with it are matched as if they were written in lower case.
function matchedText(label: string, plainNames: ReadonlySet<string>): string | undefined {
  if (label === label.toLowerCase()) {
    return undefined;
  }
  for (let length = label.length; length > 0; length--) {
    const start = label.slice(0, length).toLowerCase();
    if (plainNames.has(start)) {
      return start + label.slice(length);
    }
  }
  return undefined;
}

// Unlike T-SQL's inTypedOrder this doesn't look at what is typed. That would need the list again at every letter, and here each
// one waits for the parser: until it answers, Enter would take an item of the list made for fewer letters.
export function inPostgresOrder(items: Suggestion[]): Suggestion[] {
  // What a name typed without quotes can mean, in any schema. So of "Film" on the search path and archive.film, Film takes
  // archive.film: that is how PostgreSQL reads the name.
  const plainNames = new Set(items.filter(item => isName(item) && quoteIdentifier(item.label) === item.label).map(item => item.label));
  // Items whose names differ at most in case stand together, where the first kind among them has its place. Otherwise the table
  // "Orders" would come before the function orders, which is what orders means.
  const groups = new Map<string, string>();
  for (const { label, sortText } of items.filter(isName)) {
    const low = label.toLowerCase();
    // The list comes with its kinds in order: columns, tables, functions.
    if (!groups.has(low)) {
      groups.set(low, sortText);
    }
  }

  return items.map(item => {
    if (!isName(item)) {
      return item;
    }
    const { label, kind, place = 0 } = item;
    const low = label.toLowerCase();
    // The name as PostgreSQL reads it without quotes, then what needs no schema. A column that needs its table's name is still
    // the column that was typed.
    const isFolded = label === low;
    const isPlain = kind === 'column' || item.insertText === quoteIdentifier(label);
    return {
      ...item,
      // \u0001 sorts before every character a name can go on with: film, then "film (old)".
      sortText: `${groups.get(low)}\u0001${isFolded ? 0 : 1}${isPlain ? 0 : 1}${item.sortText[0]}${String(place).padStart(4, '0')}`,
      filterText: matchedText(label, plainNames),
    };
  });
}
