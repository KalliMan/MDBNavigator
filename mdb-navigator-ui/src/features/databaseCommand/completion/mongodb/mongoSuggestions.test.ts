import { describe, expect, it } from 'vitest'
import { loadEditorOrder } from '../editorOrder.testing'
import { quoted } from './mongoSuggestions'
import { suggestionsAt } from './mongoTesting'

const inEditorOrder = await loadEditorOrder()
const inOrder = (marked: string, word: string) => inEditorOrder(suggestionsAt(marked), word).map(item => item.label)

describe('the list as the editor shows it', () => {
  it('has the collections in front of the methods, and the fields in front of the operators', () => {
    expect(inOrder('db.¦', '').slice(0, 6)).toEqual(['films', 'fs.files', 'my-films', 'people', 'recent', 'createCollection'])
    expect(inOrder('db.films.find({ ¦', '').slice(0, 3)).toEqual(['_id', 'cast', 'cast.name'])
    expect(inOrder('db.films.find({ ¦', '').slice(-2)).toEqual(['$or', '$text'])
  })

  it('has the conditions first inside a field', () => {
    expect(inOrder('db.films.find({ studio: { ¦', '')[0]).toBe('$all')
    expect(inOrder('db.films.find({ studio: { ¦', '').slice(-2)).toEqual(['address', 'name'])
  })

  it('has a name typed in full first, so that Enter never takes a longer one', () => {
    expect(inOrder('db.films.find¦', 'find').slice(0, 2)).toEqual(['find', 'findOne'])
    expect(inOrder('db.films.find({ studio¦', 'studio').slice(0, 2)).toEqual(['studio', 'studio.address'])
    expect(inOrder('db.films.find({ year: { $gt¦', '$gt').slice(0, 2)).toEqual(['$gt', '$gte'])
  })

  it('finds what is typed in quotes, in other letters and behind a dot', () => {
    expect(inOrder('db.films.find({ "stu¦"', '"stu')[0]).toBe('studio')
    expect(inOrder('db.films.aggregate([{ $group: { _id: "$ti¦"', '"$ti')[0]).toBe('$title')
    expect(inOrder('db.films.find({ TI¦', 'TI')[0]).toBe('title')
    expect(inOrder('db.films.find({ studio.ad¦', 'studio.ad').slice(0, 2)).toEqual(['studio.address', 'studio.address.city'])
    expect(inOrder('db.films.find({ city¦', 'city')).toContain('studio.address.city')
  })
})

describe('the list', () => {
  it('says what each name is', () => {
    const details = new Map(suggestionsAt('db.¦').map(item => [item.label, `${item.kind} ${item.detail}`]))
    expect(details.get('films')).toBe('table collection')
    expect(details.get('recent')).toBe('view view')
    expect(details.get('stats')).toBe('function method')
    expect(suggestionsAt('db.films.find({ ¦').find(item => item.label === 'studio.name')).toMatchObject({ kind: 'column', detail: 'string' })
  })

  it('has the words without the database', () => {
    expect(suggestionsAt('db.films.¦', null).length).toBeGreaterThan(20)
    expect(suggestionsAt('db.films.find({ ¦', null).map(item => item.label)).toContain('$or')
  })

  it('has each name once', () => {
    for (const text of ['db.films.aggregate([{ $setWindowFields: { output: { a: { ¦', 'db.films.aggregate([{ $unionWith: "films" }, { $sort: { ¦']) {
      const labels = suggestionsAt(text).map(item => item.label)
      expect(new Set(labels).size, text).toBe(labels.length)
    }
  })
})

it('a text is written so that it is read as the same one', () => {
  expect(quoted('my "note"', '"')).toBe('"my \\"note\\""')
  expect(quoted('my "note"', "'")).toBe('\'my "note"\'')
  expect(quoted("it's a \\", "'")).toBe("'it\\'s a \\\\'")
})
