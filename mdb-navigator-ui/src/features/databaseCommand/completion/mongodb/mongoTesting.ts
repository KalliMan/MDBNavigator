// For the tests of the MongoDB completion: a database, and what is offered at the ¦ of a text.
import type { CompletionSchema } from '../../../../models/schema/completion/completionSchema';
import type { Suggestion } from '../completionItems';
import { readMongo } from './mongoContext';
import { buildMongoSuggestions } from './mongoSuggestions';

const relation = (name: string, written: string, fields: string, kind: 'table' | 'view' = 'table') => ({
  schema: 'shop', name, written, kind,
  columns: fields.split(', ').filter(Boolean).map(field => ({ name: field.split(':')[0], dataType: field.split(':')[1] })),
});

export const SHOP: CompletionSchema = {
  connectionId: 'c', databaseName: 'shop', caseSensitive: true, searchPath: ['shop'], schemas: ['shop'], functions: [], truncated: false,
  relations: [
    relation('films', 'db.films', '_id:objectId, title:string, year:int, studio:document, studio.name:string, studio.address:document, studio.address.city:string, cast:array, cast.name:string, my note:string'),
    relation('fs.files', 'db.fs.files', '_id:objectId, filename:string'),
    relation('my-films', 'db.getCollection("my-films")', '_id:int'),
    relation('people', 'db.people', '_id:int, name:string, born:date'),
    relation('recent', 'db.recent', 'title:string', 'view'),
  ],
};

export function suggestionsAt(marked: string, schema: CompletionSchema | null = SHOP): Suggestion[] {
  const offset = marked.indexOf('¦');
  const cursor = readMongo(marked.replace('¦', ''), offset);
  return cursor ? buildMongoSuggestions(schema, cursor) : [];
}

// The names in the list, those of one kind when it is given.
export const offered = (marked: string, ...kinds: string[]) =>
  suggestionsAt(marked).filter(item => kinds.length === 0 || kinds.includes(item.kind)).map(item => item.label);

// The text after the item was taken.
export function taken(marked: string, label: string): string {
  const offset = marked.indexOf('¦');
  const text = marked.replace('¦', '');
  const cursor = readMongo(text, offset);
  const item = suggestionsAt(marked).find(found => found.label === label);
  return cursor && item ? text.slice(0, offset - cursor.typedLength) + item.insertText + text.slice(offset + cursor.restLength) : 'not offered';
}
