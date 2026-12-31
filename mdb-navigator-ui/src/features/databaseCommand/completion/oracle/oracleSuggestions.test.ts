import { beforeAll, describe, expect, it } from 'vitest'
import type { CompletionSchema } from '../../../../models/schema/completion/completionSchema'
import { loadEditorOrder, type EditorOrder } from '../editorOrder.testing'
import { readOracle } from './oracleContext'
import { buildOracleSuggestions } from './oracleSuggestions'

const column = (name: string, dataType = 'NUMBER') => ({ name, dataType })
const schema: CompletionSchema = {
  connectionId: 'c1',
  databaseName: 'SHOP',
  caseSensitive: true,
  searchPath: ['SHOP'],
  schemas: ['SHOP'],
  relations: [
    { schema: 'SHOP', name: 'FILM', kind: 'table', columns: [column('FILM_ID'), column('TITLE', 'VARCHAR2(40 CHAR)'), column('ORDER'), column('Größe')] },
    { schema: 'SHOP', name: 'Film', kind: 'table', columns: [column('X')] },
    { schema: 'SHOP', name: 'FILM_LIST', kind: 'view', columns: [column('FILM_ID')] },
  ],
  functions: [
    { schema: 'SHOP', name: 'ADD_ONE', kind: 'function' },
    { schema: 'SHOP', name: 'FILL_ALL', kind: 'procedure' },
    { schema: 'SHOP', name: 'RENTALS', kind: 'package', members: [{ name: 'GET_FILM', kind: 'function' }, { name: 'Reset', kind: 'procedure' }] },
  ],
  truncated: false,
  namesInQuotes: ['Film', 'ORDER', 'Größe', 'Reset'],
}

const cursorAt = (marked: string) => readOracle(marked.replace('|', ''), marked.indexOf('|'))

// The list at the | of the text, without the keywords and Oracle's own functions.
function list(marked: string, { space = false, of = schema as CompletionSchema | null } = {}) {
  const cursor = cursorAt(marked)
  return cursor ? buildOracleSuggestions(of, cursor, space).filter(item => item.kind !== 'keyword' && !(item.kind === 'function' && item.detail === 'function' && !/_ONE|GET_/.test(item.label))) : []
}
const inserts = (marked: string, options = {}) => list(marked, options).map(item => item.insertText)
const details = (marked: string) => list(marked).map(item => `${item.insertText}: ${item.detail}`)
const functions = (marked: string) => {
  const cursor = cursorAt(marked)
  return cursor ? buildOracleSuggestions(schema, cursor, false).filter(item => item.kind === 'function').map(item => item.insertText) : []
}

// The whole list as the editor shows it, see editorOrder.testing.ts.
let editorOrder: EditorOrder
beforeAll(async () => { editorOrder = await loadEditorOrder() }, 60_000)
function first(marked: string) {
  const cursor = cursorAt(marked)
  const offset = marked.indexOf('|')
  return cursor ? editorOrder(buildOracleSuggestions(schema, cursor, false), marked.slice(offset - cursor.typedLength, offset))[0]?.insertText : undefined
}

describe('buildOracleSuggestions', () => {
  it('offers tables and views after FROM, in quotes where the server says so', () => {
    expect(details('select * from |')).toEqual(['FILM: table', '"Film": table', 'FILM_LIST: view'])
    expect(inserts('select * from shop.|')).toEqual(['FILM', '"Film"', 'FILM_LIST'])
    expect(inserts('select * from other.|')).toEqual([])
  })

  it('offers the columns of the table that the text means: film is FILM', () => {
    expect(details('select | from film').slice(0, 4)).toEqual(['FILM_ID: NUMBER', 'TITLE: VARCHAR2(40 CHAR)', '"ORDER": NUMBER', '"Größe": NUMBER'])
    expect(inserts('select f.| from film f')).toEqual(['FILM_ID', 'TITLE', '"ORDER"', '"Größe"'])
    expect(inserts('select f.| from "Film" f')).toEqual(['X'])
    expect(inserts('select shop.film.| from film')).toEqual(['FILM_ID', 'TITLE', '"ORDER"', '"Größe"'])
    expect(inserts('select * from film join film_list using (|)')).toContain('FILM_ID')
  })

  it('writes the alias in front of a column that two tables have as the text does', () => {
    expect(inserts('select | from film f, film_list')).toEqual(expect.arrayContaining(['f.FILM_ID', 'film_list.FILM_ID', 'TITLE']))
    expect(inserts('select | from film "f", film_list l')).toContain('"f".FILM_ID')
  })

  it('offers bare names where a column stands alone', () => {
    expect(inserts('update film set |')).toEqual(['FILM_ID', 'TITLE', '"ORDER"', '"Größe"'])
    expect(inserts('insert into film_list (|)')).toEqual(['FILM_ID'])
  })

  it('offers functions and packages where a value fits, procedures and packages where a statement does', () => {
    expect(details('select |')).toEqual(['ADD_ONE: function', 'RENTALS: package'])
    expect(details('exec |')).toEqual(['FILL_ALL: procedure', 'RENTALS: package'])
    expect(details('begin |')).toEqual(['FILL_ALL: procedure', 'RENTALS: package'])
    expect(details('drop package |')).toEqual(['RENTALS: package'])
    expect(details('drop procedure |')).toEqual(['FILL_ALL: procedure'])
    expect(inserts('grant execute on |')).toEqual(['FILM', '"Film"', 'FILM_LIST', 'ADD_ONE', 'FILL_ALL', 'RENTALS'])
  })

  it("offers what a package has after its name and a dot", () => {
    expect(details('select rentals.|')).toEqual(['GET_FILM: function'])
    expect(details('select * from rentals.|')).toEqual(['GET_FILM: function'])
    expect(details('select shop.rentals.|')).toEqual(['GET_FILM: function'])
    expect(details('exec rentals.|')).toEqual(['GET_FILM: function', '"Reset": procedure'])
    expect(details('begin rentals.|')).toEqual(['GET_FILM: function', '"Reset": procedure'])
    expect(inserts('select "rentals".|')).toEqual([])
    // An alias comes first.
    expect(inserts('select rentals.| from film_list rentals')).toEqual(['FILM_ID'])
  })

  it('inserts a quoted variable with its quotes, also over the typed one', () => {
    expect(inserts('declare "My Var" number; begin My|')).toContain('"My Var"')
    expect(list('declare "My Var" number; begin "My|').find(item => item.kind === 'variable'))
      .toMatchObject({ label: 'My Var', insertText: '"My Var"', filterText: '"My Var' })
  })

  it('offers variables in PL/SQL, and tables where a type fits', () => {
    expect(details('declare v_id number; begin select film_id into |')).toEqual(['v_id: variable'])
    expect(inserts('declare v_id number; begin v_id := |')).toEqual(['ADD_ONE', 'RENTALS', 'v_id'])
    expect(inserts('declare v |')).toEqual(['FILM', '"Film"', 'FILM_LIST'])
    expect(inserts('declare v film.|')).toEqual(['FILM_ID', 'TITLE', '"ORDER"', '"Größe"'])
    expect(inserts('create table t (a |')).toEqual([])
  })

  it("offers the columns of a trigger's rows", () => {
    expect(inserts('create trigger r before insert on film_list for each row begin :new.|')).toEqual(['FILM_ID'])
  })

  it('offers the names that the text makes', () => {
    expect(details('with a as (select 1 from dual) select * from |').slice(0, 1)).toEqual(['a: common table expression'])
  })

  it("offers Oracle's functions in the case of the typed word", () => {
    expect(functions('select nv|')).toContain('nvl')
    expect(functions('select NV|')).toContain('NVL')
    expect(functions('select "nv|')).not.toContain('nvl')
    expect(functions('|')).toEqual([])
  })

  it('opens by a space only for a list worth it', () => {
    expect(inserts('select * from |', { space: true })).toHaveLength(3)
    expect(inserts('select |', { space: true })).toEqual([])
    expect(inserts('select | from film_list', { space: true })).toContain('FILM_ID')
  })

  it("has Oracle's own words without a schema", () => {
    expect(inserts('select * from |', { of: null })).toEqual([])
    const cursor = cursorAt('sel|')
    expect(cursor && buildOracleSuggestions(null, cursor, false).map(item => item.insertText)).toContain('select')
  })
})

describe('the order in the editor', () => {
  it.each([
    ['select * from fil|', 'FILM'],
    // Typed in full: it stays as it is, and Enter makes a line break.
    ['select * from film|', 'film'],
    ['select * from Film|', 'Film'],
    ['select * from "Film|', '"Film"'],
    ['select * from "Fi|', '"Film"'],
    ['select * from "FI|', 'FILM'],
    ['select ord| from film', '"ORDER"'],
    ['select film_id| from film f, film_list l', 'f.FILM_ID'],
    ['select tit| from film', 'TITLE'],
    ['select nvl|', 'nvl'],
    ['select rentals.get|', 'GET_FILM'],
    ['begin|', 'begin'],
    ['begin null; end|', 'end'],
    ['SEL|', 'SELECT'],
    ['select * from film wh|', 'where'],
    ['select * from film fi|', undefined],
    ['create table a (b num|', 'number'],
    ['declare v film.title%ty|', 'type'],
    ['declare v_id number; begin v_i|', 'v_id'],
  ])('%s: %s', (text, expected) => {
    expect(first(text)).toBe(expected)
  })
})
