// What stands in the brackets of a command before the cursor, as far as it is there: the documents, lists and calls, of which the last ones may
// still be open. It never fails: what makes no sense is skipped, for the list that is offered must not depend on a mistake further up.
import type { MongoToken } from './mongoTokens';

export interface MongoEntry {
  key: string;
  value: MongoValue;
}

// open: the cursor is in it. key: where the next key goes. inside: in its last value. nothing: behind a value, where a comma is due.
export type MongoValue =
  | { kind: 'document'; entries: MongoEntry[]; open: false | 'key' | 'inside' | 'nothing' }
  | { kind: 'list'; items: MongoValue[]; open: false | 'inside' | 'nothing' }
  // The value isn't there yet: the cursor stands in its place.
  | { kind: 'missing' }
  | { kind: 'text'; text: string }
  // A number, a word, a call such as ObjectId("…").
  | { kind: 'other'; text: string; open: boolean };

export const isOpen = (value: MongoValue): boolean => value.kind === 'missing' || (value.kind !== 'text' && value.open !== false);

// The server's limit is 90 too (MongoScriptLimits), and this one calls itself.
export const MAX_DEPTH = 90;

export class ValueReader {
  private readonly tokens: MongoToken[];
  position: number;

  constructor(tokens: MongoToken[], position: number) {
    this.tokens = tokens;
    this.position = position;
  }

  get next(): MongoToken | undefined {
    return this.tokens[this.position];
  }

  takeIf(symbol: string): boolean {
    const isNext = this.next?.symbol === symbol;
    this.position += isNext ? 1 : 0;
    return isNext;
  }

  // The values up to the closing bracket, behind the opening one.
  list(close: ']' | ')'): MongoValue & { kind: 'list' } {
    const items: MongoValue[] = [];
    while (!this.takeIf(close)) {
      const item = this.value();
      items.push(item);
      if (isOpen(item)) {
        return { kind: 'list', items, open: 'inside' };
      }
      this.skipTo(',', close);
      if (!this.next) {
        return { kind: 'list', items, open: 'nothing' };
      }
      this.takeIf(',');
    }
    return { kind: 'list', items, open: false };
  }

  private value(): MongoValue {
    const { next } = this;
    if (!next) {
      return { kind: 'missing' };
    }
    if (next.symbol === ',' || next.symbol === ']' || next.symbol === ')' || next.symbol === '}') {
      return { kind: 'other', text: '', open: false };
    }
    this.position++;
    if (next.symbol === '{') {
      return this.document();
    }
    if (next.symbol === '[') {
      return this.list(']');
    }
    if (next.kind === 'name') {
      return { kind: 'text', text: next.text };
    }
    if (next.text === 'new' || next.symbol === '-') {
      // new Date(…), -1
      const rest = this.next ? this.value() : null;
      return { kind: 'other', text: next.text + (rest?.kind === 'other' ? rest.text : ''), open: rest === null || isOpen(rest) };
    }
    // What a call takes is no field and no operator.
    return { kind: 'other', text: next.text, open: next.kind === 'word' && this.takeIf('(') && this.list(')').open !== false };
  }

  private document(): MongoValue {
    const entries: MongoEntry[] = [];
    while (!this.takeIf('}')) {
      const key = this.next;
      if (!key) {
        return { kind: 'document', entries, open: 'key' };
      }
      this.position++;
      if (key.kind === 'symbol' || key.kind === 'other') {
        continue;
      }
      // Also over the rest of address.city: 5, which needs quotes.
      this.skipTo(':', ',', '}');
      if (!this.next) {
        return { kind: 'document', entries, open: 'nothing' };
      }
      if (this.takeIf(':')) {
        const value = this.value();
        entries.push({ key: key.text, value });
        if (isOpen(value)) {
          return { kind: 'document', entries, open: 'inside' };
        }
        this.skipTo(',', '}');
        if (!this.next) {
          return { kind: 'document', entries, open: 'nothing' };
        }
      }
      this.takeIf(',');
    }
    return { kind: 'document', entries, open: false };
  }

  private skipTo(...symbols: string[]): void {
    while (this.next && !symbols.includes(this.next.symbol)) {
      this.position++;
    }
  }
}

export function entryOf(value: MongoValue | undefined, key: string): MongoValue | undefined {
  return value?.kind === 'document' ? value.entries.find(entry => entry.key === key)?.value : undefined;
}

export const textOf = (value: MongoValue | undefined): string | null => value?.kind === 'text' ? value.text : null;
