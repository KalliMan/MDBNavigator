// The fields that the documents have at a place in a command: those of the collection, and in a pipeline what the stages before it made of
// them. A guess, for a list that is offered: what it can't tell keeps the fields as they are.
import { entryOf, textOf, type MongoEntry, type MongoValue } from './mongoValues';

export interface MongoField {
  // "address.city"
  path: string;
  // '' where nobody knows it.
  type: string;
}

export type FieldsOf = (collection: string) => readonly MongoField[];

// Not the fields themselves: the text is read before the collections are loaded.
export type FieldSource = (fieldsOf: FieldsOf) => readonly MongoField[];

export const fieldsOfCollection = (name: string): FieldSource => fieldsOf => fieldsOf(name);
export const NO_FIELDS: FieldSource = () => [];

const isInside = (path: string, parent: string) => path.startsWith(`${parent}.`);
const isAt = (path: string, parent: string) => path === parent || isInside(path, parent);
const named = (path: string, type = ''): MongoField => ({ path, type });

// Those inside a field, with their paths from there on: "city" of address.
export const fieldsInside = (source: FieldSource, parent: string): FieldSource => fieldsOf => inside(source(fieldsOf), parent);

const inside = (fields: readonly MongoField[], parent: string) =>
  fields.filter(field => isInside(field.path, parent)).map(field => named(field.path.slice(parent.length + 1), field.type));

const under = (parent: string, fields: readonly MongoField[]) => fields.map(field => named(`${parent}.${field.path}`, field.type));

const without = (fields: readonly MongoField[], paths: string[]) => fields.filter(field => !paths.some(path => isAt(field.path, path)));

// The new ones take the place of those with the same names.
const withAdded = (fields: readonly MongoField[], added: MongoField[]) => [...without(fields, added.map(field => field.path)), ...added];

// "$address" is the field, and "$$ROOT" none.
const pathIn = (value: MongoValue) => /^\$([^$].*)$/s.exec(textOf(value) ?? '')?.[1];

// What a value that is calculated gives to the field with this name: a copy of another field with all that is in it, a new document, or
// something else.
function calculated(name: string, value: MongoValue, fields: readonly MongoField[]): MongoField[] {
  const path = pathIn(value);
  if (path !== undefined) {
    return [named(name, fields.find(field => field.path === path)?.type), ...under(name, inside(fields, path))];
  }
  if (value.kind === 'document' && value.entries.every(entry => !entry.key.startsWith('$'))) {
    return [named(name, 'document'), ...under(name, value.entries.flatMap(entry => calculated(entry.key, entry.value, fields)))];
  }
  return [named(name)];
}

const isWord = (value: MongoValue, ...words: string[]) => value.kind === 'other' && words.includes(value.text);

function projected(entries: MongoEntry[], fields: readonly MongoField[]): readonly MongoField[] {
  const isLeftOut = (entry: MongoEntry) => isWord(entry.value, '0', 'false');
  const rest = entries.filter(entry => entry.key !== '_id');
  const id = entries.find(entry => entry.key === '_id');
  if (rest.some(isLeftOut) || (rest.length === 0 && id && isLeftOut(id))) {
    return without(fields, entries.filter(isLeftOut).map(entry => entry.key));
  }
  const kept = (path: string) => fields.filter(field => isAt(field.path, path));
  return [
    ...(id === undefined ? kept('_id') : []),
    ...entries.filter(entry => !isLeftOut(entry)).flatMap(({ key, value }) =>
      isWord(value, '1', 'true') ? kept(key).length > 0 ? kept(key) : [named(key)] : calculated(key, value, fields)),
  ];
}

const keysOf = (value: MongoValue | undefined) => value?.kind === 'document' ? value.entries : [];

// name: the stage's.
function afterStage(fields: readonly MongoField[], name: string, value: MongoValue, fieldsOf: FieldsOf): readonly MongoField[] {
  const text = (key: string) => textOf(entryOf(value, key));
  const newNames = (key: string) => keysOf(entryOf(value, key)).map(entry => named(entry.key));
  switch (name) {
    case '$project':
      return projected(keysOf(value), fields);
    case '$addFields':
    case '$set':
      return withAdded(fields, keysOf(value).flatMap(entry => calculated(entry.key, entry.value, fields)));
    case '$unset':
      return without(fields, (value.kind === 'list' ? value.items : [value]).flatMap(item => textOf(item) ?? []));
    case '$group':
      return keysOf(value).flatMap(entry => entry.key === '_id' ? calculated('_id', entry.value, fields) : [named(entry.key)]);
    case '$bucket':
    case '$bucketAuto':
      return [named('_id'), ...(entryOf(value, 'output') ? newNames('output') : [named('count', 'int')])];
    case '$sortByCount':
      return [...calculated('_id', value, fields), named('count', 'int')];
    case '$count':
      return [named(textOf(value) ?? 'count', 'int')];
    case '$facet':
      return keysOf(value).map(entry => named(entry.key, 'array'));
    case '$replaceRoot':
      return afterStage(fields, '$replaceWith', entryOf(value, 'newRoot') ?? { kind: 'missing' }, fieldsOf);
    case '$replaceWith': {
      const path = pathIn(value);
      return path !== undefined ? inside(fields, path)
        : value.kind === 'document' && keysOf(value).every(entry => !entry.key.startsWith('$')) ? keysOf(value).flatMap(entry => calculated(entry.key, entry.value, fields))
        : fields;
    }
    case '$lookup':
    case '$graphLookup': {
      const [from, as] = [text('from'), text('as')];
      const pipeline = entryOf(value, 'pipeline');
      const joined = from === null ? [] : pipeline?.kind === 'list' ? afterStages(fieldsOfCollection(from), pipeline.items)(fieldsOf) : fieldsOf(from);
      return as === null ? fields : withAdded(fields, [named(as, 'array'), ...under(as, joined)]);
    }
    case '$unionWith': {
      const other = textOf(value) ?? text('coll');
      const more = other === null ? [] : fieldsOf(other);
      return [...fields, ...more.filter(field => !fields.some(known => known.path === field.path))];
    }
    case '$setWindowFields':
      return withAdded(fields, newNames('output'));
    case '$geoNear':
      return withAdded(fields, [text('distanceField'), text('includeLocs')].flatMap(path => path === null ? [] : [named(path)]));
    case '$unwind': {
      const index = text('includeArrayIndex');
      return index === null ? fields : withAdded(fields, [named(index, 'long')]);
    }
    default:
      return fields;
  }
}

export function afterStages(source: FieldSource, stages: readonly MongoValue[]): FieldSource {
  return stages.length === 0 ? source : fieldsOf => stages.reduce<readonly MongoField[]>(
    (fields, stage) => stage.kind === 'document' && stage.entries.length > 0 ? afterStage(fields, stage.entries[0].key, stage.entries[0].value, fieldsOf) : fields,
    source(fieldsOf));
}
