import { describe, expect, it } from 'vitest'
import type { CompletionSchema } from '../../../models/schema/completion/completionSchema'
import { buildSuggestions, findRelation, type CursorContext } from './completionItems'

const schema: CompletionSchema = {
  connectionId: 'c1',
  databaseName: 'pagila',
  searchPath: ['public'],
  schemas: ['demo', 'public'],
  relations: [
    { schema: 'public', name: 'actor', kind: 'table', columns: [
      { name: 'actor_id', dataType: 'integer' }, { name: 'first_name', dataType: 'text' }, { name: 'last_update', dataType: 'timestamp without time zone' }] },
    { schema: 'public', name: 'film', kind: 'table', columns: [
      { name: 'film_id', dataType: 'integer' }, { name: 'last_update', dataType: 'timestamp without time zone' }] },
    { schema: 'public', name: 'actor_info', kind: 'view', columns: [{ name: 'actor_id', dataType: 'integer' }] },
    { schema: 'demo', name: 'measurements', kind: 'table', columns: [{ name: 'value', dataType: 'numeric' }] },
    { schema: 'demo', name: 'Mixed Case', kind: 'table', columns: [{ name: 'Order Id', dataType: 'integer' }] },
    { schema: 'demo', name: 'actor', kind: 'table', columns: [{ name: 'other', dataType: 'text' }] },
  ],
  functions: [
    { schema: 'public', name: 'film_in_stock', kind: 'function' },
    { schema: 'demo', name: 'demo_fn', kind: 'function' },
  ],
  truncated: false,
}

const none: CursorContext = {
  wantsRelations: false, wantsColumns: false, wantsFunctions: false,
  keywords: [], dotted: null, tables: [], openedBySpace: false,
}
const context = (overrides: Partial<CursorContext>): CursorContext => ({ ...none, ...overrides })
const inserts = (items: { insertText: string }[]) => items.map(i => i.insertText)

describe('buildSuggestions after a dot', () => {
  it('gives the columns of the table an alias stands for', () => {
    const items = buildSuggestions(schema, context({
      dotted: ['a'], tables: [{ schema: null, name: 'actor', alias: 'a' }], keywords: ['SELECT'],
    }))
    expect(inserts(items)).toEqual(['actor_id', 'first_name', 'last_update'])
    expect(items[0].detail).toBe('integer')
  })

  it('gives a schema its relations and functions, inserted without the schema', () => {
    const items = buildSuggestions(schema, context({ dotted: ['demo'], keywords: ['SELECT'] }))
    expect(inserts(items)).toEqual(['measurements', '"Mixed Case"', 'actor', 'demo_fn'])
  })

  it('gives the columns of a relation named before the dot', () => {
    expect(inserts(buildSuggestions(schema, context({ dotted: ['film'] })))).toEqual(['film_id', 'last_update'])
  })

  it('gives the columns of schema.table', () => {
    expect(inserts(buildSuggestions(schema, context({ dotted: ['demo', 'Mixed Case'] })))).toEqual(['"Order Id"'])
  })

  it('gives nothing for an unknown name, for too many parts, or without a schema', () => {
    expect(buildSuggestions(schema, context({ dotted: ['nope'], keywords: ['SELECT'] }))).toEqual([])
    expect(buildSuggestions(schema, context({ dotted: ['a', 'b', 'c'] }))).toEqual([])
    expect(buildSuggestions(null, context({ dotted: ['a'], keywords: ['SELECT'] }))).toEqual([])
  })
})

describe('buildSuggestions elsewhere', () => {
  it('offers relations and schemas where a relation fits, before the keywords', () => {
    const items = buildSuggestions(schema, context({ wantsRelations: true, keywords: ['LATERAL'] }))
    const kinds = items.map(i => i.kind)
    expect(kinds.indexOf('keyword')).toBeGreaterThan(kinds.lastIndexOf('table'))
    expect(items.filter(i => i.kind === 'keyword').map(i => i.label)).toEqual(['LATERAL'])
    expect(items.find(i => i.insertText === 'actor_info')?.kind).toBe('view')
    expect(items.filter(i => i.kind === 'schema').map(i => i.label)).toEqual(['demo', 'public'])
    // The sort text puts keywords last even when a client sorts by it.
    const sorted = [...items].sort((x, y) => x.sortText.localeCompare(y.sortText))
    expect(sorted[sorted.length - 1].kind).toBe('keyword')
  })

  it('qualifies a relation outside the search path, and quotes names that need it', () => {
    const items = buildSuggestions(schema, context({ wantsRelations: true }))
    expect(inserts(items)).toContain('demo.measurements')
    expect(inserts(items)).toContain('demo."Mixed Case"')
    expect(inserts(items)).toContain('actor')
  })

  it('lists two relations with the same name in different schemas, told apart by their detail', () => {
    const items = buildSuggestions(schema, context({ wantsRelations: true })).filter(i => i.label === 'actor' && i.kind === 'table')
    expect(items.map(i => i.insertText).sort()).toEqual(['actor', 'demo.actor'])
    expect(items.map(i => i.detail).sort()).toEqual(['demo · table', 'public · table'])
  })

  it('gives the columns of the statement tables, and qualifies a name that two of them have', () => {
    const items = buildSuggestions(schema, context({
      wantsColumns: true,
      tables: [{ schema: null, name: 'actor', alias: 'a' }, { schema: null, name: 'film', alias: null }],
    }))
    expect(inserts(items)).toEqual(['actor_id', 'first_name', 'a.last_update', 'film_id', 'film.last_update'])
    expect(items.find(i => i.insertText === 'a.last_update')?.detail).toContain('a')
  })

  it('offers functions by name only', () => {
    const items = buildSuggestions(schema, context({ wantsFunctions: true }))
    expect(inserts(items)).toEqual(['film_in_stock', 'demo.demo_fn'])
    expect(items.every(i => i.kind === 'function')).toBe(true)
  })

  it('gives nothing after a space where no name fits', () => {
    expect(buildSuggestions(schema, context({ openedBySpace: true, keywords: ['SELECT'] }))).toEqual([])
  })

  it('still gives keywords when asked for (Ctrl+Space)', () => {
    expect(inserts(buildSuggestions(schema, context({ keywords: ['SELECT', 'FROM'] })))).toEqual(['SELECT', 'FROM'])
  })

  it('gives only keywords while no schema is loaded', () => {
    const items = buildSuggestions(null, context({ wantsRelations: true, wantsColumns: true, keywords: ['LATERAL'] }))
    expect(inserts(items)).toEqual(['LATERAL'])
  })

  it('counts a table that the parser and the fallback both found once', () => {
    const items = buildSuggestions(schema, context({
      wantsColumns: true,
      tables: [{ schema: null, name: 'film', alias: null }, { schema: 'public', name: 'film', alias: null }],
    }))
    expect(inserts(items)).toEqual(['film_id', 'last_update'])
  })
})

describe('findRelation', () => {
  it('prefers the search path for an unqualified name', () => {
    expect(findRelation(schema, { schema: null, name: 'actor' })?.schema).toBe('public')
  })

  it('falls back to any schema', () => {
    expect(findRelation(schema, { schema: null, name: 'measurements' })?.schema).toBe('demo')
  })

  it('uses the schema when given, and compares exactly', () => {
    expect(findRelation(schema, { schema: 'demo', name: 'actor' })?.columns[0].name).toBe('other')
    expect(findRelation(schema, { schema: 'public', name: 'Actor' })).toBeNull()
  })
})
