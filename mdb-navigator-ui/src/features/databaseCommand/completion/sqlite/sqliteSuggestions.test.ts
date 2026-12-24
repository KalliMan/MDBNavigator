import { beforeAll, describe, expect, it } from 'vitest'
import type { CompletionSchema } from '../../../../models/schema/completion/completionSchema'
import { loadEditorOrder, type EditorOrder } from '../editorOrder.testing'
import { readSqlite } from './sqliteContext'
import { buildSqliteSuggestions } from './sqliteSuggestions'

const column = (name: string, dataType = 'INTEGER') => ({ name, dataType })
const schema: CompletionSchema = {
  connectionId: 'c1',
  databaseName: 'shop.db',
  searchPath: ['main'],
  schemas: ['main'],
  relations: [
    { schema: 'main', name: 'Customers', kind: 'table', columns: [column('Id'), column('Name', 'varchar(40)'), column('order', '')] },
    { schema: 'main', name: 'customer_list', kind: 'view', columns: [column('Id')] },
    { schema: 'main', name: 'Order Items', kind: 'table', columns: [column('Id'), column('Item No'), column('ties')] },
  ],
  functions: [],
  truncated: false,
}

const cursorAt = (marked: string) => readSqlite(marked.replace('|', ''), marked.indexOf('|'))

// The list at the | of the text, without the keywords and SQLite's own functions.
function list(marked: string, { space = false, of = schema as CompletionSchema | null } = {}) {
  const cursor = cursorAt(marked)
  return cursor ? buildSqliteSuggestions(of, cursor, space).filter(item => item.kind !== 'keyword' && item.kind !== 'function') : []
}
const inserts = (marked: string, options = {}) => list(marked, options).map(item => item.insertText)
const details = (marked: string) => list(marked).map(item => `${item.insertText}: ${item.detail}`)
const functions = (marked: string) => {
  const cursor = cursorAt(marked)
  return cursor ? buildSqliteSuggestions(schema, cursor, false).filter(item => item.kind === 'function').map(item => item.insertText) : []
}

// The whole list as the editor shows it, see editorOrder.testing.ts.
let editorOrder: EditorOrder
beforeAll(async () => { editorOrder = await loadEditorOrder() }, 60_000)
function first(marked: string) {
  const cursor = cursorAt(marked)
  const offset = marked.indexOf('|')
  return cursor ? editorOrder(buildSqliteSuggestions(schema, cursor, false), marked.slice(offset - cursor.typedLength, offset))[0]?.insertText : undefined
}

describe('buildSqliteSuggestions', () => {
  it('offers tables and views after FROM, without a schema, and what can be read like a table', () => {
    expect(details('select * from |')).toEqual(['Customers: table', 'customer_list: view', '"Order Items": table'])
    expect(functions('select * from |')).toContain('json_each')
    expect(functions('update |')).toEqual([])
    expect(inserts('select * from main.|')).toEqual(['Customers', 'customer_list', '"Order Items"'])
    expect(inserts('select * from temp.|')).toEqual([])
  })

  it("offers the columns of the statement's tables with their declared types", () => {
    expect(details('select | from customers')).toEqual(['Id: INTEGER', 'Name: varchar(40)', '"order": '])
    expect(inserts('select C.| from customers c')).toEqual(['Id', 'Name', '"order"'])
    expect(inserts('select main.customers.| from customers')).toEqual(['Id', 'Name', '"order"'])
  })

  it('names the table of a column that two of them have', () => {
    expect(details('select i| from customers c, "Order Items"').slice(0, 1)).toEqual(['c.Id: INTEGER · c'])
    expect(inserts('select | from customers c, "Order Items"')).toContain('"Order Items".Id')
  })

  it('offers bare names where SQLite takes no table in front', () => {
    expect(inserts('update customers set |')).toEqual(['Id', 'Name', '"order"'])
    expect(inserts('update customers set customers.|')).toEqual([])
    expect(inserts('insert into customers (|)')).toEqual(['Id', 'Name', '"order"'])
    expect(inserts('select * from customers join "Order Items" using (|)')).toEqual(['Id', 'Name', '"order"', '"Item No"', 'ties'])
    expect(inserts('create trigger r update of | on customers begin')).toEqual(['Id', 'Name', '"order"'])
  })

  it("offers a trigger's rows and their columns", () => {
    const trigger = 'create trigger r after insert on customers begin '
    expect(inserts(`${trigger}update "Order Items" set ties = |`)).toEqual(['Id', '"Item No"', 'ties', 'new'])
    expect(inserts(`${trigger}select new.|`)).toEqual(['Id', 'Name', '"order"'])
    expect(inserts(`${trigger}select N|`)).toContain('NEW')
    expect(inserts('insert into customers (id) values (1) on conflict do update set name = excluded.|')).toEqual(['Id', 'Name', '"order"'])
  })

  it('offers the columns of json_each', () => {
    expect(inserts("select j.| from json_each('[]') j")).toEqual(['key', 'value', 'type', 'atom', 'id', 'parent', 'fullkey', 'path'])
    expect(details("select | from json_each('[]')")).toContain('fullkey: ')
  })

  it('offers the names that the script makes', () => {
    expect(details('create temp table "my t"(x); with a as (select 1) select * from |').slice(0, 2)).toEqual([
      'a: common table expression', '"my t": temporary table'])
  })

  it('offers functions where a value fits, in the case of the typed word', () => {
    expect(functions('select |')).toEqual(expect.arrayContaining(['count', 'iif', 'unixepoch']))
    expect(functions('select COU|')).toContain('COUNT')
    expect(functions('select "cou|')).toEqual([])
    expect(functions('|')).toEqual([])
  })

  it('opens by a space only for a list worth it', () => {
    expect(inserts('select * from |', { space: true })).toHaveLength(3)
    expect(inserts('select |', { space: true })).toEqual([])
    expect(inserts('select | from customers', { space: true })).toHaveLength(3)
    expect(inserts('select id | from customers', { space: true })).toEqual([])
  })

  it("has SQLite's own words without a schema", () => {
    expect(inserts('select * from |', { of: null })).toEqual([])
    const cursor = cursorAt('sel|')
    expect(cursor && buildSqliteSuggestions(null, cursor, false).map(item => item.insertText)).toContain('select')
  })
})

describe('the order in the editor', () => {
  it.each([
    ['select * from cust|', 'customer_list'],
    ['select * from customers|', 'Customers'],
    ['select * from "ord|', '"Order Items"'],
    ['select ti| from "Order Items"', 'ties'],
    ['select na| from customers', 'Name'],
    ['select `na|` from customers', 'Name'],
    ['select [it|] from "Order Items"', '"Item No"'],
    ['select coun|', 'count'],
    ['SEL|', 'SELECT'],
    ['select * from customers wh|', 'where'],
    ['select sum(Id) over (order by Id rows un|', 'unbounded'],
    ['select sum(Id) over (order by Id groups un|', 'unbounded'],
    ['select * from customers fi|', undefined],
    ['create table a (b nu|', 'numeric'],
    ['create table a (b |', 'ANY'],
    ['create table a (b int |', 'ABORT'],
    ['select cast(Id as re|', 'real'],
    ['alter table customers add b te|', 'text'],
    ['select * from customers where|', 'where'],
    ['select * from customers c|', undefined],
  ])('%s: %s', (text, expected) => {
    expect(first(text)).toBe(expected)
  })
})
