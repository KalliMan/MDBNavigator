// Reads the text around the cursor of a MongoDB tab: what can stand there. The statement begins where the server's MongoScriptSplitter begins
// one; what is in its brackets is read by mongoValues.ts, and what fits there is in mongoShapes.ts.
import { readAtCursor, type CursorRules, type TypedName } from '../textAtCursor';
import { argumentShape, type MongoOffer, type Shape } from './mongoShapes';
import { tokenize, type MongoQuote, type MongoToken } from './mongoTokens';
import { MAX_DEPTH, ValueReader, type MongoValue } from './mongoValues';
import { MONGO_AGGREGATE_METHODS, MONGO_COLLECTION_METHODS, MONGO_DATABASE_METHODS, MONGO_FIND_METHODS } from './mongoWords';

export type MongoContextOffer = MongoOffer
  // db.fs.: the collections that begin with "fs.", by the rest of their names.
  | { type: 'path'; prefix: string };

export interface MongoCursor extends TypedName<MongoQuote> {
  // Where a key begins. In front of a value a space is only a space.
  opensOnSpace: boolean;
  // In the order of the list.
  offers: MongoContextOffer[];
  // The keys that the document has already.
  used: string[];
}

const RULES: CursorRules<'other', MongoQuote> = {
  tokenize,
  // Directly behind a number, an expression or a text.
  endsWithoutList: ({ kind, isOpen }) => kind === 'number' || kind === 'other' || (kind === 'name' && !isOpen),
  restOfWord: /(?:[\w$]|\P{ASCII})*/uy,
  // Up to the closing quote, but not over characters that say it is another text's.
  restOfQuoted: { '"': /[^"\\\r\n,:{}[\]()]*"/y, "'": /[^'\\\r\n,:{}[\]()]*'/y },
};

// The brackets of a call are closed behind these, and nothing follows.
const ENDS_COMMAND = ['count', 'explain', 'toArray'];

interface Place {
  offers: MongoContextOffer[];
  isKey?: boolean;
  used?: string[];
}

const NOWHERE: Place = { offers: [] };
const methods = (words: readonly string[]): MongoOffer => ({ type: 'words', words, detail: 'method' });

export function readMongo(text: string, offset: number): MongoCursor | null {
  const found = readAtCursor(text, offset, RULES);
  if (!found) {
    return null;
  }
  const { before, name } = found;
  const start = offset - name.typedLength;

  // address.ci in the place of a key: the whole path is typed, and gets its quotes from the list.
  const path = name.quote === null ? startOfPath(before, start) : before.length;
  if (path < before.length) {
    const place = placeAt(text, before.slice(0, path), before[path].start, null);
    if (place.isKey) {
      return cursorAt(place, { ...name, typed: text.slice(before[path].start, offset), typedLength: offset - before[path].start });
    }
  }
  return cursorAt(placeAt(text, before, start, name.quote), name);
}

function cursorAt({ offers, isKey = false, used = [] }: Place, name: TypedName<MongoQuote>): MongoCursor | null {
  return offers.length > 0 ? { ...name, offers, used, opensOnSpace: isKey } : null;
}

// The index of the first token of "address." or "address.geo.", which ends at the position without a blank; the number of tokens without one.
function startOfPath(tokens: MongoToken[], end: number): number {
  let index = tokens.length;
  while (index >= 2 && tokens[index - 1].symbol === '.' && tokens[index - 1].end === end && tokens[index - 2].kind === 'word' && tokens[index - 2].end === end - 1) {
    index -= 2;
    end = tokens[index].start;
  }
  return index;
}

const hasLineEnd = (text: string, from: number, to: number) => /[\n\r\u2028\u2029]/.test(text.slice(from, to));

// The tokens of the statement that goes on at the position; null where the brackets are too deep to read.
// A statement also begins at a line's first "db.": in the middle of typing the one above, its brackets are open.
function statementAt(text: string, tokens: MongoToken[], position: number): MongoToken[] | null {
  let first = 0;
  let depth = 0;
  let deepest = 0;
  for (let index = 0; index <= tokens.length; index++) {
    const token = tokens[index] as MongoToken | undefined;
    const last = index > 0 ? tokens[index - 1] : undefined;
    if (last && last.symbol !== '.' && index > first) {
      const goesOn = token !== undefined && ['.', '(', '['].includes(token.symbol);
      const isNewLine = !goesOn && hasLineEnd(text, last.end, token?.start ?? position);
      const isDb = token?.kind === 'word' && token.text === 'db' && ['.', '['].includes(tokens[index + 1]?.symbol);
      if (last.symbol === ';' && depth === 0 || (isNewLine && (depth === 0 || isDb))) {
        first = index;
        depth = 0;
        deepest = 0;
      }
    }
    depth = Math.max(0, depth + (token && '([{'.includes(token.symbol || ' ') ? 1 : token && ')]}'.includes(token.symbol || ' ') ? -1 : 0));
    deepest = Math.max(deepest, depth);
  }
  return deepest > MAX_DEPTH ? null : tokens.slice(first);
}

function placeAt(text: string, before: MongoToken[], position: number, quote: MongoQuote | null): Place {
  const tokens = statementAt(text, before, position);
  if (tokens === null) {
    return NOWHERE;
  }
  if (tokens.length === 0) {
    return quote === null ? { offers: [{ type: 'words', words: ['db'], detail: 'the database' }] } : NOWHERE;
  }
  if (tokens[0].text !== 'db' || tokens[0].kind !== 'word') {
    return NOWHERE;
  }

  // The parts of the collection's name, then the method.
  const reader = new ValueReader(tokens, 1);
  let parts: string[] = [];
  let isNamed = false;
  while (true) {
    if (reader.takeIf('.')) {
      const { next } = reader;
      if (!next) {
        return quote === null ? pathPlace(parts, isNamed) : NOWHERE;
      }
      reader.position++;
      parts.push(next.text);
    } else if (reader.takeIf('[')) {
      // db["my-films"]
      const { next } = reader;
      if (!next) {
        return quote !== null && parts.length === 0 ? { offers: [{ type: 'collections' }] } : NOWHERE;
      }
      reader.position++;
      parts.push(next.text);
      if (!reader.takeIf(']')) {
        return NOWHERE;
      }
    } else if (reader.takeIf('(')) {
      const method = parts.pop() ?? '';
      const isOfDatabase = !isNamed && parts.length === 0;
      const collection = isOfDatabase ? null : parts.join('.');
      const values = reader.list(')');
      if (values.open !== false) {
        return inArguments(method, values, collection, quote);
      }
      if (method !== 'getCollection' || !isOfDatabase) {
        return afterCall(reader, method, collection, quote);
      }
      parts = values.items[0]?.kind === 'text' ? [values.items[0].text] : [];
      isNamed = true;
    } else {
      return NOWHERE;
    }
  }
}

function pathPlace(parts: string[], isNamed: boolean): Place {
  return parts.length === 0 && !isNamed ? { offers: [{ type: 'collections' }, methods(MONGO_DATABASE_METHODS)] }
    : { offers: [methods(MONGO_COLLECTION_METHODS), ...(isNamed ? [] : [{ type: 'path', prefix: `${parts.join('.')}.` } as const])] };
}

// Behind find(…) and aggregate(…).
function afterCall(reader: ValueReader, first: string, collection: string | null, quote: MongoQuote | null): Place {
  const known = collection === null ? null : first === 'find' ? MONGO_FIND_METHODS : first === 'aggregate' ? MONGO_AGGREGATE_METHODS : null;
  while (known && reader.takeIf('.')) {
    const { next } = reader;
    if (!next) {
      return quote === null ? { offers: [methods(known)] } : NOWHERE;
    }
    reader.position++;
    if (!reader.takeIf('(')) {
      return NOWHERE;
    }
    const values = reader.list(')');
    if (values.open !== false) {
      return inArguments(next.text, values, collection, quote);
    }
    if (ENDS_COMMAND.includes(next.text)) {
      return NOWHERE;
    }
  }
  return NOWHERE;
}

// The place of the cursor in the brackets of a method: down through what is open.
function inArguments(method: string, values: MongoValue & { kind: 'list' }, collection: string | null, quote: MongoQuote | null): Place {
  if (values.open !== 'inside') {
    return NOWHERE;
  }
  let shape: Shape = argumentShape(method, values.items.slice(0, -1), collection);
  let value = values.items[values.items.length - 1];
  while (true) {
    if (value.kind === 'missing') {
      return { offers: (quote === null ? shape.words : shape.texts) ?? [] };
    }
    if (value.kind === 'document') {
      if (value.open === 'key') {
        const used = value.entries.map(entry => entry.key);
        return shape.hasOneKey && used.length > 0 ? NOWHERE : { offers: shape.keys ?? [], isKey: true, used };
      }
      if (value.open !== 'inside' || !shape.member) {
        return NOWHERE;
      }
      const entry = value.entries[value.entries.length - 1];
      shape = shape.member(entry.key, value.entries.slice(0, -1));
      ({ value } = entry);
    } else if (value.kind === 'list' && value.open === 'inside' && shape.item) {
      shape = shape.item(value.items.slice(0, -1));
      value = value.items[value.items.length - 1];
    } else {
      return NOWHERE;
    }
  }
}
