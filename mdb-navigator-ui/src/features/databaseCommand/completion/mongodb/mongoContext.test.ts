import { describe, expect, it } from 'vitest'
import { readMongo } from './mongoContext'
import { offered, taken } from './mongoTesting'
import { MONGO_AGGREGATE_METHODS, MONGO_COLLECTION_METHODS, MONGO_DATABASE_METHODS, MONGO_FIELD_CONDITIONS, MONGO_FIND_METHODS, MONGO_STAGES } from './mongoWords'

const COLLECTIONS = ['films', 'fs.files', 'my-films', 'people', 'recent']
const TOP = ['_id', 'title', 'year', 'studio', 'studio.name', 'studio.address', 'studio.address.city', 'cast', 'cast.name', 'my note']

describe('what is offered in the path of a command', () => {
  it('is db where a statement begins', () => {
    for (const text of ['¦', 'd¦', 'db.films.find()\n¦', 'db.films.find(); ¦', '// a comment\nd¦', 'db.films.find(\n  { a: 1 }\n)\n\nd¦']) {
      expect(offered(text), text).toEqual(['db'])
    }
  })

  it('is every collection and method of the database behind db.', () => {
    expect(offered('db.¦')).toEqual([...COLLECTIONS, ...MONGO_DATABASE_METHODS])
    expect(offered('db.films.find()\ndb.fi¦')).toEqual([...COLLECTIONS, ...MONGO_DATABASE_METHODS])
  })

  it('is written as the server says', () => {
    expect(taken('db.my¦', 'my-films')).toBe('db.getCollection("my-films")')
    expect(taken('db.¦', 'fs.files')).toBe('db.fs.files')
    expect(taken('db.fs.fi¦', 'fs.files')).toBe('db.fs.files')
    // In place of the {collection} that a new query has.
    expect(taken('db.¦.find({})', 'films')).toBe('db.films.find({})')
    expect(taken('db.my¦.find({})', 'my-films')).toBe('db.getCollection("my-films").find({})')
    expect(taken('db["¦"]', 'my-films')).toBe('db["my-films"]')
    expect(taken("db.getCollection('m¦')", 'my-films')).toBe("db.getCollection('my-films')")
  })

  it('is every method of a collection behind its name', () => {
    for (const text of ['db.films.¦', 'db.films.fi¦', 'db["my-films"].¦', 'db.getCollection("my-films").¦', 'db.films\n  .¦']) {
      expect(offered(text), text).toEqual(MONGO_COLLECTION_METHODS)
    }
    expect(offered('db.fs.¦')).toEqual([...MONGO_COLLECTION_METHODS, 'fs.files'])
    // The name is whole there.
    expect(offered('db.getCollection("fs").¦')).toEqual(MONGO_COLLECTION_METHODS)
  })

  it('is what may follow behind find and aggregate', () => {
    expect(offered('db.films.find().¦')).toEqual(MONGO_FIND_METHODS)
    expect(offered('db.films.find({ a: 1 })\n  .sort({ a: 1 })\n  .li¦')).toEqual(MONGO_FIND_METHODS)
    expect(offered('db.films.aggregate([]).¦')).toEqual(MONGO_AGGREGATE_METHODS)
  })

  it('is nothing where nothing may follow', () => {
    for (const text of ['db.films.find().count().¦', 'db.films.findOne().¦', 'db.stats().¦', 'db.films.find() ¦', 'db ¦', 'db.films ¦', 'use films¦', 'use films ¦', 'x.¦', 'db.films.find().sort.¦']) {
      expect(offered(text), text).toEqual([])
    }
  })
})

describe('what is offered in the arguments', () => {
  it('is a field or an operator as the key of a filter', () => {
    expect(offered('db.films.find({ ¦', 'column')).toEqual(TOP)
    expect(offered('db.films.find({ ¦', 'keyword')).toContain('$or')
    expect(offered('db.films.find({ year: 1, ¦ })', 'column')).toEqual(TOP.filter(field => field !== 'year'))
    expect(offered('db.films.find({ $or: [{ year: 1 }, { ti¦', 'column')).toEqual(TOP)
    for (const method of ['findOne', 'count', 'countDocuments', 'deleteOne', 'deleteMany', 'updateOne', 'updateMany', 'replaceOne', 'findOneAndUpdate', 'findOneAndReplace', 'findOneAndDelete']) {
      expect(offered(`db.films.${method}({ ¦`), method).toEqual(offered('db.films.find({ ¦'))
    }
  })

  it('gets quotes where a path needs them', () => {
    expect(taken('db.films.find({ ti¦ })', 'title')).toBe('db.films.find({ title })')
    expect(taken('db.films.find({ stu¦: 1 })', 'studio.name')).toBe('db.films.find({ "studio.name": 1 })')
    expect(taken('db.films.find({ studio.na¦: 1 })', 'studio.name')).toBe('db.films.find({ "studio.name": 1 })')
    expect(taken('db.films.find({ studio.address.¦ })', 'studio.address.city')).toBe('db.films.find({ "studio.address.city" })')
    expect(taken("db.films.find({ 'stu¦': 1 })", 'studio.name')).toBe("db.films.find({ 'studio.name': 1 })")
    expect(taken('db.films.find({ "ti¦, year: 1 })', 'title')).toBe('db.films.find({ "title", year: 1 })')
    expect(taken('db.films.find({ my¦ })', 'my note')).toBe('db.films.find({ "my note" })')
    expect(taken('db.films.find({ "$o¦" })', '$or')).toBe('db.films.find({ "$or" })')
  })

  it('is a condition inside a field, with the fields of its document', () => {
    expect(offered('db.films.find({ year: { ¦')).toEqual([...MONGO_FIELD_CONDITIONS])
    expect(offered('db.films.find({ studio: { ¦', 'column')).toEqual(['name', 'address'])
    expect(offered('db.films.find({ cast: { $elemMatch: { ¦', 'column')).toEqual(['name'])
    expect(offered('db.films.find({ cast: { $elemMatch: { name: { ¦')).toContain('$regex')
  })

  it('is a value where one stands, and nothing in its quotes', () => {
    expect(offered('db.films.find({ year: ¦')).toEqual(expect.arrayContaining(['true', 'null', 'ObjectId', 'ISODate']))
    expect(offered('db.films.find({ year: { $in: [ISODate("2020-01-01"), ¦')).toContain('ObjectId')
    expect(offered('db.films.find({ title: "¦" })')).toEqual([])
    expect(offered('db.films.find({ _id: ObjectId("¦") })')).toEqual([])
    expect(offered('db.films.find({ title: { $type: "¦" } })')).toContain('string')
  })

  it('is a projection, an order, an index', () => {
    expect(offered('db.films.find({}, { ¦', 'column')).toEqual(TOP)
    expect(offered('db.films.find().sort({ year: -1, ¦', 'column')).toEqual(TOP.filter(field => field !== 'year'))
    expect(offered('db.films.find().projection({ ¦', 'column')).toEqual(TOP)
    expect(offered('db.films.find().hint({ ¦')).toEqual(TOP)
    expect(offered('db.films.createIndex({ ¦')).toEqual(TOP)
    expect(offered('db.films.createIndex({ title: "¦" })')).toEqual(['text', '2dsphere', '2d', 'hashed'])
    expect(offered('db.films.distinct("¦")')).toEqual(TOP)
    expect(offered('db.films.distinct("year", { ¦', 'column')).toEqual(TOP)
  })

  it('is an update', () => {
    expect(offered('db.films.updateOne({}, { ¦')).toContain('$set')
    expect(offered('db.films.updateOne({}, { ¦', 'column')).toEqual([])
    expect(offered('db.films.updateOne({}, { $set: { ¦')).toEqual(TOP)
    expect(offered('db.films.updateOne({}, { $set: { studio: { ¦')).toEqual(['name', 'address'])
    expect(offered('db.films.updateOne({}, { $push: { cast: { ¦')).toEqual(['name', '$each', '$position', '$slice', '$sort'])
    expect(offered('db.films.updateOne({}, { $push: { cast: { $each: [{ ¦')).toContain('name')
    expect(offered('db.films.updateOne({}, [{ ¦')).toEqual(['$addFields', '$project', '$replaceRoot', '$replaceWith', '$set', '$unset'])
    expect(offered('db.films.updateOne({}, {}, { ¦')).toEqual(['upsert', 'arrayFilters', 'collation', 'hint'])
  })

  it('is the fields of a document that is written out, without paths', () => {
    expect(offered('db.films.insertOne({ ¦')).toEqual(['_id', 'title', 'year', 'studio', 'cast', 'my note'])
    expect(offered('db.films.insertMany([{ title: "x" }, { studio: { ¦')).toEqual(['name', 'address'])
    expect(offered('db.films.insertMany([], { ¦')).toEqual(['ordered'])
    expect(offered('db.films.replaceOne({}, { ¦')).not.toContain('studio.name')
  })

  it('is the options of a method', () => {
    expect(offered('db.films.createIndex({ a: 1 }, { ¦')).toContain('partialFilterExpression')
    expect(offered('db.films.createIndex({ a: 1 }, { partialFilterExpression: { ¦', 'column')).toEqual(TOP)
    expect(offered('db.films.createIndex({ a: 1 }, { unique: ¦')).toEqual(['true', 'false'])
    expect(offered('db.films.createIndex({ a: 1 }, { name: "¦')).toEqual([])
    expect(offered('db.films.findOneAndUpdate({}, {}, { returnDocument: "¦')).toEqual(['before', 'after'])
    expect(offered('db.films.aggregate([], { ¦')).toContain('allowDiskUse')
    expect(offered('db.createCollection("a", { collation: { ¦')).toContain('locale')
    expect(offered('db.films.find().explain("¦')).toContain('executionStats')
  })
})

describe('what is offered in a pipeline', () => {
  const at = (stages: string, ...kinds: string[]) => offered(`db.films.aggregate([${stages}`, ...kinds)

  it('is a stage, also without the list', () => {
    expect(at('{ ¦')).toEqual(MONGO_STAGES)
    expect(offered('db.films.aggregate({ $match: {} }, { ¦')).toContain('$group')
    // The server takes these only as the first one, and one stage has one name.
    expect(at('{ $match: {} }, { ¦')).not.toContain('$geoNear')
    expect(at('{ $match: {}, ¦')).toEqual([])
  })

  it('is a path with its $ in the quotes of a value', () => {
    expect(at('{ $group: { _id: "¦')).toEqual(TOP.map(field => `$${field}`))
    expect(at('{ $group: { _id: "$ye¦" } }')).toContain('$year')
    expect(taken('db.films.aggregate([{ $group: { _id: "$ye¦" } }])', '$year')).toBe('db.films.aggregate([{ $group: { _id: "$year" } }])')
    expect(at('{ $unwind: "¦')).toContain('$cast')
    expect(at('{ $project: { x: { $concat: ["$title", "¦')).toContain('$title')
    expect(offered('db.films.find({ $expr: { $gt: ["¦')).toContain('$year')
  })

  it('is what a stage takes', () => {
    expect(at('{ $match: { ¦', 'column')).toEqual(TOP)
    expect(at('{ $group: { ¦')).toEqual(['_id'])
    expect(at('{ $group: { _id: null, total: { ¦')).toContain('$sum')
    expect(at('{ $group: { _id: null, total: { ¦')).not.toContain('$concat')
    expect(at('{ $group: { _id: null, total: { $sum: { ¦')).toContain('$multiply')
    expect(at('{ $sort: { ¦')).toEqual(TOP)
    expect(at('{ $unset: ["¦')).toEqual(TOP)
    expect(at('{ $addFields: { x: { $cond: { ¦')).toEqual(['if', 'then', 'else'])
    expect(at('{ $addFields: { x: { $switch: { branches: [{ ¦')).toEqual(['case', 'then'])
    expect(at('{ $setWindowFields: { sortBy: { ¦')).toEqual(TOP)
    expect(at('{ $setWindowFields: { output: { r: { ¦')).toEqual(expect.arrayContaining(['$rank', '$sum', 'window']))
    expect(at('{ $out: "¦')).toEqual(COLLECTIONS)
    expect(at('{ $merge: { into: "¦')).toEqual(COLLECTIONS)
  })

  it('is another collection and its fields in $lookup', () => {
    expect(at('{ $lookup: { ¦')).toEqual(['from', 'localField', 'foreignField', 'let', 'pipeline', 'as'])
    expect(at('{ $lookup: { from: "¦')).toEqual(COLLECTIONS)
    expect(at('{ $lookup: { from: "people", localField: "¦')).toEqual(TOP)
    expect(at('{ $lookup: { from: "people", localField: "cast.name", foreignField: "¦')).toEqual(['_id', 'name', 'born'])
    expect(at('{ $lookup: { from: "people", pipeline: [{ $match: { ¦', 'column')).toEqual(['_id', 'name', 'born'])
    expect(at('{ $lookup: { from: "people", pipeline: [{ ¦')).not.toContain('$out')
    expect(at('{ $unionWith: { coll: "people", pipeline: [{ $sort: { ¦')).toEqual(['_id', 'name', 'born'])
    expect(offered('db.createView("v", "people", [{ $match: { ¦', 'column')).toEqual(['_id', 'name', 'born'])
  })

  it.each([
    ['{ $match: { year: 1 } }, { $limit: 5 }', TOP],
    ['{ $group: { _id: "$year", n: { $sum: 1 } } }', ['_id', 'n']],
    ['{ $group: { _id: { y: "$year", s: "$studio.address" }, n: { $sum: 1 } } }', ['_id', '_id.y', '_id.s', '_id.s.city', 'n']],
    ['{ $project: { title: 1, s: "$studio" } }', ['_id', 'title', 's', 's.name', 's.address', 's.address.city']],
    ['{ $project: { _id: 0, studio: 1 } }', ['studio', 'studio.name', 'studio.address', 'studio.address.city']],
    ['{ $project: { studio: 0, cast: false } }', ['_id', 'title', 'year', 'my note']],
    ['{ $project: { _id: 0 } }', TOP.slice(1)],
    ['{ $set: { year: { $add: ["$year", 1] }, age: 5 } }', [...TOP.filter(field => field !== 'year'), 'year', 'age']],
    ['{ $unset: ["studio", "cast"] }', ['_id', 'title', 'year', 'my note']],
    ['{ $unset: "studio" }', ['_id', 'title', 'year', 'cast', 'cast.name', 'my note']],
    ['{ $count: "films" }', ['films']],
    ['{ $sortByCount: "$year" }', ['_id', 'count']],
    ['{ $bucket: { groupBy: "$year", boundaries: [1, 2] } }', ['_id', 'count']],
    ['{ $bucketAuto: { groupBy: "$year", buckets: 5, output: { all: { $sum: 1 } } } }', ['_id', 'all']],
    ['{ $facet: { a: [], b: [] } }', ['a', 'b']],
    ['{ $replaceRoot: { newRoot: "$studio" } }', ['name', 'address', 'address.city']],
    ['{ $replaceWith: { t: "$title" } }', ['t']],
    ['{ $replaceWith: { $mergeObjects: ["$studio", { a: 1 }] } }', TOP],
    ['{ $lookup: { from: "people", localField: "a", foreignField: "b", as: "p" } }', [...TOP, 'p', 'p._id', 'p.name', 'p.born']],
    ['{ $lookup: { from: "people", pipeline: [{ $project: { _id: 0, born: 1 } }], as: "p" } }', [...TOP, 'p', 'p.born']],
    ['{ $unionWith: "people" }', [...TOP, 'name', 'born']],
    ['{ $setWindowFields: { sortBy: { year: 1 }, output: { place: { $rank: {} } } } }', [...TOP, 'place']],
    ['{ $unwind: { path: "$cast", includeArrayIndex: "at" } }', [...TOP, 'at']],
    ['{ $geoNear: { distanceField: "far" } }', [...TOP, 'far']],
    ['{ $nonsense: 5 }', TOP],
  ])('is the fields that the stages before it leave: %s', (stages, fields) => {
    expect(at(`${stages}, { $sort: { ¦`)).toEqual(fields)
  })
})

describe('nothing is offered', () => {
  it.each([
    'db.films.find({ // ti¦', 'db.films.find({ /* ti¦ */ })', 'db.films.find({ title: /al¦', 'db.films.find({ title: /al/i¦', 'db.films.find({ title: `al¦`',
    'db.films.find({ title: "it is \\"¦', 'db.films.find({ year: 19¦', 'db.films.find({ year ¦', 'db.films.find({ year: 1 ¦', 'db.films.find({ year: 1 } ¦',
    'db.films.find({ "title"¦', 'db.films.insertOne({ title: "a // ¦', 'db.films.dropIndex("¦', 'db.films.limit(¦', 'x({ ¦', '"¦', 'db.films.find("¦',
    'db.films.find({ title: { $gt: "¦', 'db.films.updateOne({}, { $inc: { year: "¦',
  ])('at %s', text => expect(offered(text)).toEqual([]))
})

describe('the statement of the cursor', () => {
  it('begins where the server begins one', () => {
    expect(offered('db.people.find({ a: 1 })\ndb.films.find({ ¦', 'column')).toEqual(TOP)
    expect(offered('db.people.find({ a: 1 }); db.films.find({ ¦', 'column')).toEqual(TOP)
    expect(offered('db.films\n  // here\n  .find({\n    year: 1,\n    ¦\n  })\ndb.people.find()', 'column')).toContain('title')
  })

  it('is found below one that is not closed', () => {
    expect(offered('db.people.find({ name: \ndb.films.find({ ¦', 'column')).toEqual(TOP)
    expect(offered('db.people.find({ name: "x\ndb.¦')).toContain('films')
    expect(offered('db.people.find({ name: 1 }))\ndb.films.find({ ¦', 'column')).toEqual(TOP)
  })

  it('may be nested as deep as the server reads it, and no deeper', () => {
    const nested = (depth: number) => `db.films.find(${'{ $and: ['.repeat(depth)}{ ¦`
    expect(offered(nested(44), 'column')).toEqual(TOP)
    expect(offered(nested(46))).toEqual([])
    expect(offered(nested(100_000))).toEqual([])
    expect(offered(`${nested(100_000).replace('¦', '')}\ndb.¦`)).toContain('films')
  })
})

describe('a typed space', () => {
  const opens = (text: string) => readMongo(text, text.length)?.opensOnSpace
  it('opens the list only where a key begins', () => {
    expect(opens('db.films.find({ ')).toBe(true)
    expect(opens('db.films.find({ year: 1, ')).toBe(true)
    expect(opens('db.films.find({ year: ')).toBe(false)
    expect(opens('db.films.find({}, ')).toBeFalsy()
    expect(opens('db.films.find({ year: { $in: [1, ')).toBe(false)
  })
})
