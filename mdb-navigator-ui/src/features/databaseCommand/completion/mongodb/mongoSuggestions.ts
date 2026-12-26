import type { CompletionRelation, CompletionSchema } from '../../../../models/schema/completion/completionSchema';
import type { Suggestion, SuggestionKind } from '../completionItems';
import type { MongoContextOffer, MongoCursor } from './mongoContext';
import type { FieldsOf } from './mongoFields';
import type { MongoQuote } from './mongoTokens';

interface Item {
  label: string;
  kind: SuggestionKind;
  detail: string;
  // As it is written without quotes, and the text inside them.
  bare: string;
  text: string;
}

const COLLECTION_START = 'db.';

// A key that needs no quotes, as the server writes one (MongoLiterals.Key).
const isPlainKey = (name: string) => /^[A-Za-z_$][\w$]*$/.test(name);

export const quoted = (text: string, quote: MongoQuote) => quote + text.replace(/["'\\]/g, found => found === quote || found === '\\' ? `\\${found}` : found) + quote;

// db.films, or getCollection("my-films") behind the db. that is typed already. The server says which (MongoNames.Collection).
const collectionItem = (relation: CompletionRelation): Item => ({
  label: relation.name, kind: relation.kind, detail: relation.kind === 'view' ? 'view' : 'collection',
  bare: relation.written?.startsWith(COLLECTION_START) ? relation.written.slice(COLLECTION_START.length) : `getCollection(${quoted(relation.name, '"')})`,
  text: relation.name,
});

function itemsOf(offer: MongoContextOffer, relations: readonly CompletionRelation[], fieldsOf: FieldsOf): Item[] {
  switch (offer.type) {
    case 'collections':
      return relations.map(collectionItem);
    // Only one that is written with its dots.
    case 'path':
      return relations.filter(relation => relation.name.startsWith(offer.prefix) && relation.written === COLLECTION_START + relation.name)
        .map(relation => ({ ...collectionItem(relation), bare: relation.name.slice(offer.prefix.length) }));
    case 'fields':
      return offer.fields(fieldsOf).filter(field => !offer.isDirect || !field.path.includes('.')).map(({ path, type }) => ({
        label: offer.dollar ? `$${path}` : path, kind: 'column', detail: type,
        bare: isPlainKey(path) ? path : quoted(path, '"'), text: offer.dollar ? `$${path}` : path,
      }));
    default:
      return offer.words.map(word => ({ label: word, kind: offer.detail === 'method' ? 'function' : 'keyword', detail: offer.detail, bare: word, text: word }));
  }
}

// How the editor is to order the list, as inTypedOrder in tsqlSuggestions.ts, which explains it: what begins with the typed letters is matched
// as if it were written that way, so that sortText decides. A name typed in full comes first.
function toSuggestion({ label, kind, detail, bare, text }: Item, rank: number, { typed, quote }: MongoCursor): Suggestion {
  const matched = label.toLowerCase().startsWith(typed.toLowerCase()) ? typed + label.slice(typed.length) : label;
  const isWhole = typed !== '' && label.toLowerCase() === typed.toLowerCase();
  return {
    label, kind, detail,
    insertText: quote === null ? bare : quoted(text, quote),
    sortText: `${isWhole ? label === typed ? 0 : 1 : rank + 2}${label.toLowerCase()}`,
    filterText: quote === null ? matched : quote + matched,
  };
}

export function buildMongoSuggestions(schema: CompletionSchema | null, cursor: MongoCursor): Suggestion[] {
  const relations = schema?.relations ?? [];
  const fieldsOf: FieldsOf = name => relations.find(relation => relation.name === name)?.columns.map(column => ({ path: column.name, type: column.dataType })) ?? [];
  const seen = new Set<string>(cursor.used);
  return cursor.offers.flatMap((offer, rank) => itemsOf(offer, relations, fieldsOf)
    // One name once: $and is a condition and an expression, and a field can be made twice.
    .filter(({ label }) => !seen.has(label) && seen.add(label))
    .map(item => toSuggestion(item, rank, cursor)));
}
