// What fits where in the arguments of a command. A shape is a kind of value: which keys a document has there, which words and texts can stand
// there, and the shapes of what is inside it. The words themselves are in mongoWords.ts, as the server has them; what else a stage or an
// operator takes is here, for the list only.
import {
  MONGO_ACCUMULATORS, MONGO_CONSTRUCTORS, MONGO_EXPRESSIONS, MONGO_FIELD_CONDITIONS, MONGO_FILTER_CONDITIONS, MONGO_OPTIONS, MONGO_STAGES,
  MONGO_UPDATES, MONGO_WINDOW_FUNCTIONS,
} from './mongoWords';
import { afterStages, fieldsInside, fieldsOfCollection, NO_FIELDS, type FieldSource } from './mongoFields';
import { entryOf, textOf, type MongoEntry, type MongoValue } from './mongoValues';

export type MongoOffer =
  // dollar: "$title", the value of the field. isDirect: without address.city, where a document is written out.
  | { type: 'fields'; fields: FieldSource; dollar?: boolean; isDirect?: boolean }
  | { type: 'words'; words: readonly string[]; detail: string }
  | { type: 'collections' };

export interface Shape {
  // The keys of a document that stands here.
  keys?: MongoOffer[];
  // Only one key: a stage.
  hasOneKey?: boolean;
  // What can stand here by itself, and in quotes.
  words?: MongoOffer[];
  texts?: MongoOffer[];
  // Inside a document: before are the entries in front of the key. Inside a list: the items in front.
  member?: (key: string, before: readonly MongoEntry[]) => Shape;
  item?: (before: readonly MongoValue[]) => Shape;
}

const NOTHING: Shape = {};
const list = (item: Shape): Shape => ({ item: () => item });
const words = (detail: string, ...found: (string | readonly string[])[]): MongoOffer => ({ type: 'words', words: found.flat(), detail });
const optionKeys = (names: string) => words('option', names.split(' '));
const texts = (names: string): Shape => ({ texts: [words('value', names.split(' '))] });

const LITERALS = [words('value', 'true', 'false', 'null'), words('type', MONGO_CONSTRUCTORS)];
const VALUE: Shape = { words: LITERALS, item: () => VALUE };
const FLAG: Shape = { words: [words('value', 'true', 'false')] };
const COLLECTION: Shape = { texts: [{ type: 'collections' }] };

const fieldName = (fields: FieldSource): Shape => ({ texts: [{ type: 'fields', fields }] });

const COLLATION: Shape = {
  keys: [optionKeys('locale strength caseLevel caseFirst numericOrdering alternate maxVariable backwards')],
  member: key => key === 'caseLevel' || key === 'numericOrdering' || key === 'backwards' ? FLAG
    : key === 'caseFirst' ? texts('upper lower off') : key === 'alternate' ? texts('non-ignorable shifted') : NOTHING,
};

// ---- Filters ----

const filterOperators = words('filter operator', MONGO_FILTER_CONDITIONS);

function filter(fields: FieldSource): Shape {
  return {
    keys: [{ type: 'fields', fields }, filterOperators],
    member: key => key === '$and' || key === '$or' || key === '$nor' ? list(filter(fields))
      : key === '$expr' ? expression(fields)
      : key === '$text' ? { keys: [optionKeys('$search $language $caseSensitive $diacriticSensitive')], member: option => option.endsWith('Sensitive') ? FLAG : NOTHING }
      : key.startsWith('$') ? NOTHING
      : condition(fieldsInside(fields, key)),
  };
}

const TYPE_NAMES = 'double string object array binData objectId bool date null regex int timestamp long decimal minKey maxKey number';

// The value of a field in a filter. inside: the fields of the document in it.
function condition(inside: FieldSource): Shape {
  return {
    keys: [words('condition', MONGO_FIELD_CONDITIONS), { type: 'fields', fields: inside, isDirect: true }],
    words: LITERALS,
    member: key => {
      switch (key) {
        case '$not':
          return condition(NO_FIELDS);
        // Of the items, which are documents or plain values.
        case '$elemMatch': {
          const items = filter(inside);
          return { ...items, keys: [...items.keys ?? [], words('condition', MONGO_FIELD_CONDITIONS)] };
        }
        case '$exists':
          return FLAG;
        case '$type':
          return { ...texts(TYPE_NAMES), item: () => texts(TYPE_NAMES) };
        case '$near':
        case '$nearSphere':
          return { keys: [optionKeys('$geometry $maxDistance $minDistance')] };
        case '$geoWithin':
        case '$geoIntersects':
          return { keys: [optionKeys(key === '$geoWithin' ? '$geometry $box $center $centerSphere $polygon' : '$geometry')] };
        default:
          return key.startsWith('$') ? VALUE : written(fieldsInside(inside, key));
      }
    },
  };
}

// ---- Documents, orders, updates ----

// A document that is written out, to insert it or to compare with it.
function written(fields: FieldSource): Shape {
  return {
    keys: [{ type: 'fields', fields, isDirect: true }], words: LITERALS,
    member: key => written(fieldsInside(fields, key)), item: () => written(fields),
  };
}

const order = (fields: FieldSource): Shape => ({
  keys: [{ type: 'fields', fields }], member: () => ({ keys: [words('expression', '$meta')], member: () => texts('textScore') }),
});

const indexKeys = (fields: FieldSource): Shape => ({ keys: [{ type: 'fields', fields }], member: () => texts('text 2dsphere 2d hashed') });

const assigned = (fields: FieldSource, member: (inside: FieldSource) => Shape): Shape => ({
  keys: [{ type: 'fields', fields }], member: key => member(fieldsInside(fields, key)),
});

function update(fields: FieldSource): Shape {
  return {
    keys: [words('update operator', MONGO_UPDATES)],
    member: key => {
      switch (key) {
        case '$set':
        case '$setOnInsert':
          return assigned(fields, written);
        case '$rename':
          return assigned(fields, () => fieldName(fields));
        case '$pull':
          return assigned(fields, condition);
        case '$push':
        case '$addToSet':
          return assigned(fields, inside => {
            const item = written(inside);
            return {
              ...item, keys: [...item.keys ?? [], optionKeys(key === '$push' ? '$each $position $slice $sort' : '$each')],
              member: (option, before) => option === '$sort' ? order(inside) : option === '$each' ? list(item) : item.member!(option, before),
            };
          });
        case '$currentDate':
          return assigned(fields, () => ({ ...FLAG, keys: [optionKeys('$type')], member: () => texts('date timestamp') }));
        case '$bit':
          return assigned(fields, () => ({ keys: [optionKeys('and or xor')] }));
        default:
          return assigned(fields, () => VALUE);
      }
    },
    // The other form: a pipeline that makes the new document.
    item: before => stage(afterStages(fields, before), UPDATE_STAGES),
  };
}

// ---- What is calculated ----

const ARGUMENTS = new Map(Object.entries({
  $cond: 'if then else', $convert: 'input to onError onNull', $dateAdd: 'startDate unit amount timezone', $dateDiff: 'startDate endDate unit timezone startOfWeek',
  $dateFromParts: 'year month day hour minute second millisecond timezone', $dateFromString: 'dateString format timezone onError onNull',
  $dateSubtract: 'startDate unit amount timezone', $dateToParts: 'date timezone iso8601', $dateToString: 'date format timezone onNull',
  $dateTrunc: 'date unit binSize timezone startOfWeek', $filter: 'input as cond limit', $firstN: 'input n', $getField: 'field input', $lastN: 'input n',
  $let: 'vars in', $ltrim: 'input chars', $map: 'input as in', $maxN: 'input n', $median: 'input method', $minN: 'input n', $percentile: 'input p method',
  $reduce: 'input initialValue in', $regexFind: 'input regex options', $regexFindAll: 'input regex options', $regexMatch: 'input regex options',
  $replaceAll: 'input find replacement', $replaceOne: 'input find replacement', $rtrim: 'input chars', $setField: 'field input value',
  $sortArray: 'input sortBy', $switch: 'branches default', $trim: 'input chars', $unsetField: 'field input', $zip: 'inputs useLongestLength defaults',
  // Only as accumulators.
  $bottom: 'output sortBy', $bottomN: 'output sortBy n', $top: 'output sortBy', $topN: 'output sortBy n',
  // Only in $setWindowFields.
  $derivative: 'input unit', $expMovingAvg: 'input N alpha', $integral: 'input unit', $shift: 'output by default',
}));

// calculators: the operators that fit here. inside: the names a document that is made here can have.
function expression(fields: FieldSource, calculators: MongoOffer = words('expression', MONGO_EXPRESSIONS), inside: FieldSource = NO_FIELDS): Shape {
  const plain: Shape = {
    keys: [calculators, { type: 'fields', fields: inside, isDirect: true }],
    words: LITERALS,
    texts: [{ type: 'fields', fields, dollar: true }],
    member: key => calculation(key, fields, fieldsInside(inside, key)),
    item: () => expression(fields),
  };
  return plain;
}

function calculation(operator: string, fields: FieldSource, inside: FieldSource): Shape {
  const plain = expression(fields, undefined, inside);
  const names = ARGUMENTS.get(operator);
  if (names === undefined) {
    return plain;
  }
  return {
    ...plain,
    keys: [optionKeys(names)],
    member: argument => argument === 'sortBy' ? order(fields)
      : argument === 'branches' ? list({ keys: [optionKeys('case then')], member: () => expression(fields) })
      : argument === 'unit' ? texts('year quarter month week day hour minute second millisecond')
      : argument === 'to' ? texts('double string objectId bool date int long decimal')
      : argument === 'method' ? texts('approximate')
      : expression(fields),
  };
}

const accumulated = (fields: FieldSource) => expression(fields, words('accumulator', MONGO_ACCUMULATORS));

// ---- Pipelines ----

const UPDATE_STAGES = ['$addFields', '$project', '$replaceRoot', '$replaceWith', '$set', '$unset'];
// The server takes them nowhere else.
const FIRST_STAGES = ['$collStats', '$geoNear', '$indexStats', '$planCacheStats', '$search', '$searchMeta', '$vectorSearch'];
const LAST_STAGES = ['$merge', '$out'];

// isInside: the pipeline is a part of a stage or of a view, and writes nothing.
function stagesAt(before: readonly MongoValue[], isInside: boolean): readonly string[] {
  return MONGO_STAGES.filter(name => !(before.length > 0 && FIRST_STAGES.includes(name)) && !(isInside && LAST_STAGES.includes(name)));
}

const pipeline = (fields: FieldSource, isInside: boolean): Shape => ({ item: before => stage(afterStages(fields, before), stagesAt(before, isInside)) });

const shapeOf = (shapes: Record<string, Shape>, key: string) => new Map(Object.entries(shapes)).get(key);

// A document with these keys, and the shapes of those that have one.
const options = (names: string, shapes: Record<string, Shape> = {}): Shape => ({
  keys: [optionKeys(names)], member: key => shapeOf(shapes, key) ?? NOTHING,
});

const projection = (fields: FieldSource): Shape => ({
  keys: [{ type: 'fields', fields }],
  member: key => expression(fields, words('expression', MONGO_EXPRESSIONS, '$elemMatch'), fieldsInside(fields, key)),
});

const computed = (fields: FieldSource): Shape => ({
  keys: [{ type: 'fields', fields }], member: key => expression(fields, undefined, fieldsInside(fields, key)),
});

// Names of the user's own, each with a value.
const newNames = (value: Shape, known: string[] = [], of: (key: string) => Shape = () => value): Shape => ({ keys: known.length > 0 ? [words('field', known)] : [], member: of });

function stage(fields: FieldSource, names: readonly string[]): Shape {
  return { keys: [words('stage', names)], hasOneKey: true, member: name => argumentOf(name, fields) };
}

function argumentOf(name: string, fields: FieldSource): Shape {
  const value = expression(fields);
  const field = fieldName(fields);
  const fieldList: Shape = list(field);
  switch (name) {
    case '$match':
      return filter(fields);
    case '$project':
      return projection(fields);
    case '$addFields':
    case '$set':
      return computed(fields);
    case '$unset':
      return { ...field, ...fieldList };
    case '$group':
      return newNames(value, ['_id'], key => key === '_id' ? value : accumulated(fields));
    case '$sort':
      return order(fields);
    case '$sortByCount':
    case '$replaceWith':
    case '$redact':
      return value;
    case '$replaceRoot':
      return options('newRoot', { newRoot: value });
    case '$unwind': {
      const path: Shape = { texts: value.texts };
      return { ...options('path includeArrayIndex preserveNullAndEmptyArrays', { path, preserveNullAndEmptyArrays: FLAG }), ...path };
    }
    case '$bucket':
      return options('groupBy boundaries default output', { groupBy: value, boundaries: VALUE, default: VALUE, output: newNames(accumulated(fields)) });
    case '$bucketAuto':
      return options('groupBy buckets output granularity', {
        groupBy: value, output: newNames(accumulated(fields)), granularity: texts('R5 R10 R20 R40 R80 1-2-5 E6 E12 E24 E48 E96 E192 POWERSOF2'),
      });
    case '$facet':
      return newNames(pipeline(fields, true));
    case '$sample':
      return options('size');
    case '$lookup':
      return joining('from localField foreignField let pipeline as', from => ({
        from: COLLECTION, localField: field, foreignField: fieldName(from), let: newNames(value), pipeline: pipeline(from, true),
      }));
    case '$graphLookup':
      return joining('from startWith connectFromField connectToField as maxDepth depthField restrictSearchWithMatch', from => ({
        from: COLLECTION, startWith: value, connectFromField: fieldName(from), connectToField: fieldName(from), restrictSearchWithMatch: filter(from),
      }));
    case '$unionWith':
      return { ...joining('coll pipeline', from => ({ coll: COLLECTION, pipeline: pipeline(from, true) })), ...COLLECTION };
    case '$out':
      return { ...options('db coll', { coll: COLLECTION }), ...COLLECTION };
    case '$merge':
      return {
        ...options('into on let whenMatched whenNotMatched', {
          into: { ...options('db coll', { coll: COLLECTION }), ...COLLECTION }, on: { ...field, ...fieldList }, let: newNames(value),
          whenMatched: { ...texts('replace keepExisting merge fail'), ...pipeline(fields, true) }, whenNotMatched: texts('insert discard fail'),
        }),
        ...COLLECTION,
      };
    case '$geoNear':
      return options('near distanceField spherical query maxDistance minDistance distanceMultiplier includeLocs key', { spherical: FLAG, query: filter(fields), key: field });
    case '$setWindowFields':
      return options('partitionBy sortBy output', {
        partitionBy: value, sortBy: order(fields),
        output: newNames(expression(fields, words('window function', [...new Set([...MONGO_WINDOW_FUNCTIONS, ...MONGO_ACCUMULATORS])], 'window'))),
      });
    case '$densify':
      return options('field partitionByFields range', { field, partitionByFields: fieldList, range: options('step unit bounds') });
    case '$fill':
      return options('partitionBy partitionByFields sortBy output', { partitionBy: value, partitionByFields: fieldList, sortBy: order(fields), output: assigned(fields, () => options('value method', { value, method: texts('linear locf') })) });
    case '$collStats':
      return options('latencyStats storageStats count queryExecStats');
    default:
      return NOTHING;
  }
}

// A stage that reads another collection, the one that its "from" or "coll" in front of the cursor names.
const joining = (names: string, shapesOf: (from: FieldSource) => Record<string, Shape>): Shape => ({
  keys: [optionKeys(names)],
  member: (key, before) => {
    const all: MongoValue = { kind: 'document', entries: [...before], open: false };
    const from = textOf(entryOf(all, 'from') ?? entryOf(all, 'coll'));
    return shapeOf(shapesOf(from === null ? NO_FIELDS : fieldsOfCollection(from)), key) ?? NOTHING;
  },
});

// ---- The arguments of the methods ----

// Numbers, and what the user makes up. All that have no shape and aren't here are true or false.
const OTHER_OPTIONS = 'maxTimeMS let arrayFilters name expireAfterSeconds default_language language_override bits min max'.split(' ');

function optionsOf(method: string, fields: FieldSource): Shape {
  const names = MONGO_OPTIONS.filter(option => option.startsWith(`${method}.`)).map(option => option.slice(method.length + 1));
  const shapes: Record<string, Shape> = {
    collation: COLLATION, sort: order(fields), projection: projection(fields), partialFilterExpression: filter(fields), hint: indexKeys(fields),
    weights: { keys: [{ type: 'fields', fields }] }, wildcardProjection: { keys: [{ type: 'fields', fields }] }, returnDocument: texts('before after'),
  };
  return {
    keys: [words('option', names)],
    member: key => shapeOf(shapes, key) ?? (OTHER_OPTIONS.includes(key) ? NOTHING : FLAG),
  };
}

// The argument at the index of a method, with those in front of it. collection: null for a method of the database.
export function argumentShape(method: string, before: readonly MongoValue[], collection: string | null): Shape {
  const fields = collection === null ? NO_FIELDS : fieldsOfCollection(collection);
  const index = before.length;
  const at = (...shapes: Shape[]) => shapes[index] ?? NOTHING;
  switch (method) {
    case 'getCollection':
      return at(COLLECTION);
    case 'createCollection':
      return at(NOTHING, optionsOf(method, fields));
    case 'createView':
      return at(NOTHING, COLLECTION, pipeline(fieldsOfCollection(textOf(before[1]) ?? ''), true));
    case 'find':
    case 'findOne':
      return at(filter(fields), projection(fields));
    case 'count':
    case 'countDocuments':
    case 'deleteOne':
    case 'deleteMany':
      return at(filter(fields));
    case 'distinct':
      return at(fieldName(fields), filter(fields));
    case 'insertOne':
      return at(written(fields));
    case 'insertMany':
      return at(list(written(fields)), optionsOf(method, fields));
    case 'updateOne':
    case 'updateMany':
    case 'findOneAndUpdate':
      return at(filter(fields), update(fields), optionsOf(method, fields));
    case 'replaceOne':
    case 'findOneAndReplace':
      return at(filter(fields), written(fields), optionsOf(method, fields));
    case 'findOneAndDelete':
      return at(filter(fields), optionsOf(method, fields));
    case 'createIndex':
      return at(indexKeys(fields), optionsOf(method, fields));
    case 'aggregate': {
      // The stages in a list, or as arguments of their own.
      if (index > 0 && before[0].kind === 'list') {
        return at(NOTHING, optionsOf(method, fields));
      }
      const stages = pipeline(fields, false);
      const own = stages.item!(before);
      return index === 0 ? { ...own, ...stages } : own;
    }
    // After find(…).
    case 'sort':
      return at(order(fields));
    case 'projection':
      return at(projection(fields));
    case 'dropIndex':
    case 'hint':
      return at(indexKeys(fields));
    case 'collation':
      return at(COLLATION);
    case 'explain':
      return at(texts('queryPlanner executionStats allPlansExecution'));
    default:
      return NOTHING;
  }
}
