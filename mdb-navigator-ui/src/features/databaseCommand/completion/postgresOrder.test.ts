import { beforeAll, describe, expect, it } from 'vitest'
import type { CompletionSchema } from '../../../models/schema/completion/completionSchema'
import { buildSuggestions, type CursorContext } from './completionItems'
import { loadEditorOrder, type EditorOrder } from './editorOrder.testing'
import { inPostgresOrder } from './postgresOrder'

const relation = (schema: string, name: string, kind: 'table' | 'view' = 'table', ...columns: string[]) =>
  ({ schema, name, kind, columns: columns.map(column => ({ name: column, dataType: 'text' })) })
const fn = (schema: string, name: string) => ({ schema, name, kind: 'function' as const })

const schema: CompletionSchema = {
  connectionId: 'c1',
  databaseName: 'shop',
  searchPath: ['public'],
  schemas: ['archive', 'person', 'public', 'zoo'],
  // The server sorts by schema, so archive comes before public.
  relations: [
    relation('archive', 'film'), relation('archive', 'film_2019'), relation('archive', 'calc'), relation('archive', 'places'),
    relation('archive', 'FILM_ACTOR'), relation('person', 'person'),
    relation('public', 'film', 'table', 'film_id', 'title', 'Title'), relation('public', 'Film'), relation('public', 'FilmShelf'),
    relation('public', 'dog', 'view'), relation('zoo', 'dog'),
  ],
  functions: [fn('archive', 'rate'), fn('public', 'calc'), fn('public', 'film'), fn('public', 'rate')],
  truncated: false,
}

const table: Partial<CursorContext> = { wantsRelations: true, keywords: ['ONLY', 'IF EXISTS'] }
const source: Partial<CursorContext> = { wantsRelations: true, wantsFunctions: true, keywords: ['ONLY', 'LATERAL'] }
const expression: Partial<CursorContext> = {
  wantsColumns: true, wantsFunctions: true, keywords: ['TIES', 'TITLE'], tables: [{ schema: null, name: 'film', alias: null }],
}

const contextOf = (context: Partial<CursorContext>): CursorContext => ({
  wantsRelations: false, wantsColumns: false, wantsFunctions: false, keywords: [], dotted: null, tables: [], openedBySpace: false, ...context,
})

let editorOrder: EditorOrder
beforeAll(async () => { editorOrder = await loadEditorOrder() }, 60_000)

// What the editor lists for the typed text, the first one being what Enter and Tab take. A typed quote is matched as in
// completionService.ts.
function list(typed: string, context: Partial<CursorContext> = table, of: CompletionSchema = schema): string[] {
  const items = inPostgresOrder(buildSuggestions(of, contextOf(context)))
  const matched = typed.startsWith('"') ? items.map(item => ({ ...item, filterText: `"${item.label}` })) : items
  return editorOrder(matched, typed).map(item => item.insertText)
}

describe('inPostgresOrder', () => {
  it('takes the object a plain name means, whatever the order and the kind', () => {
    expect(list('film').slice(0, 2)).toEqual(['film', 'archive.film'])
    // After FROM the function film is listed too, as film.
    expect(list('film', source).slice(0, 3)).toEqual(['film', 'film', 'archive.film'])
    expect(list('dog')).toEqual(['dog', 'zoo.dog'])
    for (const typed of ['', 'f', 'fil', 'do', 'og', 'm']) {
      const inserts = list(typed)
      for (const [plain, other] of [['film', 'archive.film'], ['dog', 'zoo.dog']]) {
        expect(inserts.includes(plain), typed).toBe(inserts.includes(other))
        expect(inserts.indexOf(plain), typed).toBeLessThanOrEqual(inserts.indexOf(other))
      }
    }
  })

  it('follows the search path, and writes the schema of what it hides', () => {
    const of = { ...schema, searchPath: ['archive', 'public'] }
    expect(list('film', table, of).slice(0, 2)).toEqual(['film', 'public.film'])
    expect(buildSuggestions(of, contextOf(table)).find(item => item.insertText === 'film')?.detail).toBe('archive · table')
    expect(list('film', table, { ...schema, searchPath: [] })[0]).toBe('archive.film')
  })

  it('reads a name without quotes in lower case', () => {
    for (const typed of ['film', 'Film', 'FILM', 'FILm']) {
      expect(list(typed)[0], typed).toBe('film')
      expect(list(typed, source)[0], typed).toBe('film')
    }
    expect(list('DOG')).toEqual(['dog', 'zoo.dog'])
    expect(list('Title', expression)[0]).toBe('title')
  })

  it('reads a name in quotes as it is written', () => {
    expect(list('"film').slice(0, 2)).toEqual(['film', 'archive.film'])
    expect(list('"Film')[0]).toBe('"Film"')
    expect(list('"FILM')[0]).toBe('archive."FILM_ACTOR"')
    expect(list('"dog')).toEqual(['dog', 'zoo.dog'])
  })

  it('still finds a mixed-case name by the start of a word in it', () => {
    expect(list('shelf')).toEqual(['"FilmShelf"'])
    expect(list('films')[0]).toBe('"FilmShelf"')
    expect(list('actor')).toEqual(['archive."FILM_ACTOR"'])
  })

  it('keeps functions apart from tables', () => {
    const of = { ...schema, searchPath: ['public', 'archive'] }
    // Both are plain: a table and a function don't hide each other.
    expect(list('calc', source, of)).toEqual(['calc', 'calc'])
    expect(list('calc', table, of)).toEqual(['calc'])
    // archive isn't on the search path: a plain calc can only be the function.
    expect(list('calc', source)).toEqual(['calc', 'archive.calc'])
    expect(list('rate', source, of)).toEqual(['rate', 'archive.rate'])
  })

  const only = (relations: CompletionSchema['relations'], functions: CompletionSchema['functions'] = [], searchPath = ['public']): CompletionSchema =>
    ({ ...schema, relations, functions, searchPath })

  it('puts a name before longer ones, whatever character they go on with', () => {
    const of = only(['film (old)', 'Film (old 2)', 'film #2', 'film - copy', 'film!', 'film'].map(name => relation('public', name)))
    for (const typed of ['', 'fil', 'film', 'FILM']) {
      expect(list(typed, table, of)[0], typed).toBe('film')
    }
  })

  it('takes a function typed in full, not a table or column that differs in case', () => {
    const of = only([relation('public', 'Orders'), relation('public', 'film', 'table', 'Total')], [fn('public', 'orders'), fn('public', 'total')])
    for (const typed of ['ord', 'orders', 'Orders', 'ORDERS']) {
      expect(list(typed, source, of), typed).toEqual(['orders', '"Orders"'])
    }
    expect(list('total', expression, of)).toEqual(['total', '"Total"'])
    // Half typed, they stand where the table would.
    const longer = { ...of, relations: [...of.relations, relation('public', 'orders_old')] }
    expect(list('ord', source, longer)).toEqual(['orders', '"Orders"', 'orders_old'])
  })

  it('puts a column before a function of the same name, also when it needs its table', () => {
    const of = only([relation('public', 'a', 'table', 'title'), relation('public', 'b', 'table', 'title')], [fn('public', 'title')])
    const two = { ...expression, tables: ['a', 'b'].map(name => ({ schema: null, name, alias: null })) }
    expect(list('title', two, of)).toEqual(['a.title', 'b.title', 'title', 'TITLE'])
  })

  it('reads a name in lower case also when it is only in other schemas', () => {
    expect(list('PLACES', table, only([relation('archive', 'PLACES_OLD'), relation('archive', 'places')]))[0]).toBe('archive.places')
    // Even before a "Film" on the search path: without quotes Film is film.
    expect(list('Film', table, only([relation('archive', 'film'), relation('public', 'Film')]))[0]).toBe('archive.film')
  })

  it('puts a table before a function where both are plain or both need their schema', () => {
    const of = only([relation('archive', 'calc'), relation('sales', 'rate')], [fn('archive', 'calc'), fn('public', 'rate')], ['public', 'sales'])
    const kinds = (name: string) => inPostgresOrder(buildSuggestions(of, contextOf(source)))
      .filter(item => item.label === name).sort((a, b) => a.sortText < b.sortText ? -1 : 1).map(item => item.kind)
    expect(kinds('calc')).toEqual(['table', 'function'])
    expect(kinds('rate')).toEqual(['table', 'function'])
  })

  it('lists what is hidden in the order of the search path', () => {
    const path = ['s0', 's1', 's2', 's3', 's4', 's5', 's6', 's7', 's8', 's9', 's10', 's11']
    const of = only([...path].reverse().map(name => relation(name, 'film')), [], path)
    expect(list('film', table, of)).toEqual(['film', ...path.slice(1).map(name => `${name}.film`)])
  })

  it('matches a name by its capitals when only a schema or keyword has its letters', () => {
    const of = only([relation('public', 'ZooKeeper'), relation('public', 'OnlyOne')])
    expect(inPostgresOrder(buildSuggestions(of, contextOf(table))).filter(item => item.kind === 'table').map(item => item.filterText)).toEqual([undefined, undefined])
    const lower = { ...table, keywords: ['only'] }
    expect(inPostgresOrder(buildSuggestions(of, contextOf(lower))).filter(item => item.filterText !== undefined)).toEqual([])
  })

  it('writes the schema of a table that a system table can hide', () => {
    const relations = [relation('public', 'pg_class'), relation('public', 'pgbench')]
    const inserts = (...searchPath: string[]) => list('pg', table, { ...schema, searchPath, relations })
    expect(inserts('public')).toEqual(['public.pg_class', 'pgbench'])
    expect(inserts('pg_catalog', 'public')).toEqual(['public.pg_class', 'pgbench'])
    expect(inserts('public', 'pg_catalog')).toEqual(['pg_class', 'pgbench'])
  })

  it('leaves the rest of the order as it was', () => {
    expect(list('places')).toEqual(['archive.places'])
    expect(list('person')).toEqual(['person.person', 'person'])
    expect(list('ti', expression).slice(0, 2)).toEqual(['title', '"Title"'])
    expect(list('TI', expression).slice(0, 2)).toEqual(['TIES', 'TITLE'])
    expect(list('film', expression)).toEqual(['film', 'film_id'])
    expect(list('o')[0]).toBe('ONLY')
  })
})
