import { beforeAll, describe, expect, it } from 'vitest'
import type { CompletionSchema } from '../../../../models/schema/completion/completionSchema'
import { loadEditorOrder, type EditorOrder } from '../editorOrder.testing'
import { readTsql } from './tsqlContext'
import { buildTsqlSuggestions } from './tsqlSuggestions'

const int = (name: string) => ({ name, dataType: 'int' })
const schema: CompletionSchema = {
  connectionId: 'c1',
  databaseName: 'Shop',
  searchPath: ['sales', 'dbo'],
  schemas: ['dbo', 'sales', 'stock'],
  relations: [
    { schema: 'dbo', name: 'Customers', kind: 'table', columns: [int('Id'), { name: 'Name', dataType: 'nvarchar(40)' }, int('Order')] },
    { schema: 'dbo', name: 'CustomerList', kind: 'view', columns: [int('Id')] },
    { schema: 'sales', name: 'Order Items', kind: 'table', columns: [int('Id'), int('Item No')] },
    { schema: 'stock', name: 'Places', kind: 'table', columns: [int('PlaceId')] },
  ],
  functions: [
    { schema: 'dbo', name: 'AddOne', kind: 'function' },
    { schema: 'dbo', name: 'CountCustomers', kind: 'procedure' },
    { schema: 'stock', name: 'Recount', kind: 'procedure' },
  ],
  truncated: false,
}

const cursorAt = (marked: string) => readTsql(marked.replace('|', ''), marked.indexOf('|'))

// The list at the | of the text, without the keywords.
function list(marked: string, { space = false, of = schema as CompletionSchema | null } = {}) {
  const cursor = cursorAt(marked)
  return cursor ? buildTsqlSuggestions(of, cursor, space).filter(item => item.kind !== 'keyword') : []
}
const inserts = (marked: string, options = {}) => list(marked, options).map(item => item.insertText)
// The whole list as the editor shows it, see editorOrder.testing.ts.
let editorOrder: EditorOrder
beforeAll(async () => { editorOrder = await loadEditorOrder() }, 60_000)
function inEditorOrder(marked: string, { of = schema as CompletionSchema | null } = {}) {
  const cursor = cursorAt(marked)
  const offset = marked.indexOf('|')
  return cursor ? editorOrder(buildTsqlSuggestions(of, cursor, false), marked.slice(offset - cursor.typedLength, offset)) : []
}
// The text after Enter at its end; the same text: a line break (acceptSuggestionOnEnter 'smart').
function afterEnter(text: string, of: CompletionSchema | null = schema) {
  const [first] = inEditorOrder(`${text}|`, { of })
  return first ? text.slice(0, text.length - (cursorAt(`${text}|`)?.typedLength ?? 0)) + first.insertText : text
}
const columns = (marked: string, options = {}) => list(marked, options).filter(item => item.kind === 'column').map(item => item.insertText)

describe('buildTsqlSuggestions', () => {
  it('offers tables, views, schemas and functions after FROM, with a schema where one is needed', () => {
    expect(inserts('select * from |')).toEqual([
      'Customers', 'CustomerList', '[Order Items]', 'stock.Places', 'dbo', 'sales', 'stock', 'dbo.AddOne'])
  })

  it('offers no function where only a table fits', () => {
    expect(inserts('update |')).not.toContain('dbo.AddOne')
  })

  it('offers only procedures after EXEC', () => {
    expect(inserts('exec |')).toEqual(['CountCustomers', 'stock.Recount'])
    expect(inserts('exec stock.|')).toEqual(['Recount'])
    expect(inserts('exec Shop.dbo.|')).toEqual(['CountCustomers'])
    expect(inserts('drop procedure |')).toEqual(['CountCustomers', 'stock.Recount'])
  })

  it('matches names in any case', () => {
    expect(columns('select | from CUSTOMERS')).toEqual(['Id', 'Name', '[Order]'])
    expect(inserts('select C.| from customers c')).toEqual(['Id', 'Name', '[Order]'])
    expect(inserts('select * from SALES.|')).toEqual(['[Order Items]'])
  })

  it('prefers the exact name in a case-sensitive database', () => {
    const both: CompletionSchema = { ...schema, caseSensitive: true, relations: [
      { schema: 'dbo', name: 'Film', kind: 'table', columns: [int('a')] },
      { schema: 'dbo', name: 'film', kind: 'table', columns: [int('b')] }] }
    expect(inserts('select f.| from film f', { of: both })).toEqual(['b'])
    expect(inserts('select f.| from Film f', { of: both })).toEqual(['a'])
    expect(inserts('select f.| from FILM f', { of: both })).toEqual([])
  })

  describe('with one name in several schemas', () => {
    const table = (inSchema: string, name: string, kind: 'table' | 'view' = 'table') => ({ schema: inSchema, name, kind, columns: [int(inSchema)] })
    const films = (searchPath: string[], ...relations: ReturnType<typeof table>[]): CompletionSchema => ({
      ...schema, searchPath, schemas: ['archive', 'dbo', 'sales'], relations, functions: [],
    })
    const tablesOf = (of: CompletionSchema, marked = 'select * from |') => inEditorOrder(marked, { of })
      .filter(item => item.kind === 'table' || item.kind === 'view').map(item => `${item.insertText} (${item.detail})`)

    it('puts the search path first, whatever the order, the case and the kind', () => {
      expect(tablesOf(films(['dbo'], table('archive', 'film'), table('dbo', 'film')))).toEqual(['film (dbo · table)', 'archive.film (archive · table)'])
      expect(tablesOf(films(['dbo'], table('archive', 'Film'), table('dbo', 'film')))).toEqual(['film (dbo · table)', 'archive.Film (archive · table)'])
      expect(tablesOf(films(['dbo'], table('archive', 'film'), table('dbo', 'film', 'view')))).toEqual(['film (dbo · view)', 'archive.film (archive · table)'])
      expect(tablesOf(films(['dbo'], table('archive', 'film'), table('dbo', 'film')), 'drop table |')[0]).toBe('film (dbo · table)')
    })

    it('does so whatever is typed, also letters from the middle of the name', () => {
      const of = films(['dbo'], table('archive', 'order_items'), table('dbo', 'Order_Items'))
      for (const typed of ['o', 'ord', 'order_items', 'ORDER_ITEMS', 'items', 'oi', 'OI', '[ord']) {
        expect(tablesOf(of, `select * from ${typed}|`)[0], typed).toBe('Order_Items (dbo · table)')
      }
    })

    it('writes a plain name only for the object it means, and the schema for the others', () => {
      expect(tablesOf(films(['sales', 'dbo'], table('dbo', 'film'), table('sales', 'film')))).toEqual(['film (sales · table)', 'dbo.film (dbo · table)'])
      expect(tablesOf(films(['sales', 'dbo'], table('dbo', 'Film', 'view'), table('sales', 'film')))).toEqual(['film (sales · table)', 'dbo.Film (dbo · view)'])
    })

    it('does the same for procedures', () => {
      const procedure = (inSchema: string) => ({ schema: inSchema, name: 'Recount', kind: 'procedure' as const })
      const of = { ...films(['sales', 'dbo']), functions: ['archive', 'dbo', 'sales'].map(procedure) }
      expect(inEditorOrder('exec |', { of }).map(item => `${item.insertText} (${item.detail})`)).toEqual([
        'Recount (sales · procedure)', 'dbo.Recount (dbo · procedure)', 'archive.Recount (archive · procedure)'])
    })

    it('leaves two names of one schema that differ in case plain', () => {
      const of = { ...films(['dbo'], table('dbo', 'Film'), table('dbo', 'film')), caseSensitive: true }
      expect(tablesOf(of)).toEqual(['Film (dbo · table)', 'film (dbo · table)'])
    })
  })

  describe('Enter', () => {
    const table = (inSchema: string, name: string, ...columnNames: string[]) => ({ schema: inSchema, name, kind: 'table' as const, columns: columnNames.map(int) })
    const routine = (inSchema: string, name: string, kind: 'function' | 'procedure' | 'synonym') => ({ schema: inSchema, name, kind })
    const anyCase: CompletionSchema = {
      ...schema, searchPath: ['dbo'], schemas: ['archive', 'dbo', 'sales'],
      relations: [
        table('dbo', 'Invoice', 'Id'), table('dbo', 'invoice_old', 'Id'), table('dbo', 'OrderLines', 'Id'), table('dbo', 'archive', 'total'),
        table('dbo', 'Film', 'FilmId', 'Title', 'NameOf', 'OrderDate', 'UserId', 'CustomerId', 'EndDate'),
        table('archive', 'invoice_2019', 'Id'), table('archive', 'film', 'id'), table('archive', 'remote', 'id'), table('archive', 'calc', 'id'),
        table('archive', 'thing', 'id'), table('archive', 'places', 'id'),
      ],
      functions: [
        routine('dbo', 'calc', 'function'), routine('dbo', 'Purge', 'procedure'), routine('dbo', 'purge_all', 'procedure'),
        routine('dbo', 'thing', 'procedure'), routine('dbo', 'Remote', 'synonym'), routine('archive', 'Purge', 'procedure'),
      ],
    }
    const exactCase: CompletionSchema = {
      ...schema, caseSensitive: true, searchPath: ['sales', 'dbo'], schemas: ['dbo', 'sales'],
      relations: [
        table('sales', 'Film', 'SalesId'), table('dbo', 'film', 'dbo_id'), table('dbo', 'Actor', 'A'), table('dbo', 'actor', 'b'), table('dbo', 'actor_info', 'c'),
      ],
      functions: [routine('dbo', 'Purge', 'procedure'), routine('dbo', 'purge', 'procedure'), routine('dbo', 'purge_all', 'procedure')],
    }

    it('keeps a name typed in full, whatever longer names there are', () => {
      for (const [text, after] of [
        ['drop table inv', 'drop table Invoice'],
        ['exec dbo.pur', 'exec dbo.Purge'],
        ['drop table invoice', 'drop table Invoice'],
        ['drop table Invoice', 'drop table Invoice'],
        ['drop table INVOICE', 'drop table Invoice'],
        ['drop table [invoice', 'drop table Invoice'],
        ['drop table dbo.invoice', 'drop table dbo.Invoice'],
        ['update invoice', 'update Invoice'],
        ['select * from invoice', 'select * from Invoice'],
        ['exec purge', 'exec Purge'],
        ['exec dbo.purge', 'exec dbo.Purge'],
        // Only one table has the name, in a schema that has to be named.
        ['drop table places', 'drop table archive.places'],
      ]) {
        expect(afterEnter(text, anyCase), text).toBe(after)
      }
    })

    it('keeps a keyword typed in full', () => {
      for (const text of ['begin', 'begin select 1 end', 'select case when 1 = 1 then 2 end', 'select * from Film where', 'update Film set', 'select * from Film order']) {
        expect(afterEnter(text, anyCase), text).toBe(text)
      }
    })

    it('takes columns and tables before keywords, whatever their case', () => {
      for (const [typed, after] of [['ti', 'Title'], ['na', 'NameOf'], ['ord', 'OrderDate'], ['us', 'UserId'], ['cu', 'CustomerId'], ['en', 'EndDate']]) {
        expect(afterEnter(`select * from Film where ${typed}`, anyCase), typed).toBe(`select * from Film where ${after}`)
      }
      expect(afterEnter('update ord', anyCase)).toBe('update OrderLines')
    })

    it('never takes another object than the one a plain name means', () => {
      for (const [text, after] of [
        // A synonym
        ['delete from remote', 'delete from Remote'],
        ['delete from rem', 'delete from Remote'],
        ['select * from remote', 'select * from Remote'],
        // A function, which needs its schema, and a procedure, which can't be dropped as a table: the server says so.
        ['select * from calc', 'select * from dbo.calc'],
        ['drop table thing', 'drop table thing'],
        ['drop table dbo.thing', 'drop table dbo.thing'],
        ['exec film', 'exec Film'],
      ]) {
        expect(afterEnter(text, anyCase), text).toBe(after)
      }
      const { functions } = anyCase
      const hidden: CompletionSchema = {
        ...anyCase, searchPath: ['sales', 'dbo'], functions: [...functions, routine('sales', 'syn', 'synonym')], relations: [table('dbo', 'syn', 'id')],
      }
      expect(inEditorOrder('delete from sy|', { of: hidden }).slice(0, 2).map(item => item.insertText)).toEqual(['syn', 'dbo.syn'])
      expect(afterEnter('delete from syn', hidden)).toBe('delete from syn')
    })

    it('offers no columns of a table that a plain name doesn\'t mean', () => {
      expect(columns('select r.| from remote r', { of: anyCase })).toEqual([])
      expect(columns('select r.| from archive.remote r', { of: anyCase })).toEqual(['id'])
      expect(columns('select c.| from dbo.calc(1) c', { of: anyCase })).toEqual([])
    })

    it('tells names apart by their case in a case-sensitive database', () => {
      for (const [text, after] of [
        ['drop table film', 'drop table film'],
        ['drop table Film', 'drop table Film'],
        ['drop table dbo.film', 'drop table dbo.film'],
        ['drop table actor', 'drop table actor'],
        ['drop table Actor', 'drop table Actor'],
        ['drop table acto', 'drop table actor'],
        ['drop table Acto', 'drop table Actor'],
        ['exec purge', 'exec purge'],
        ['exec Purge', 'exec Purge'],
        ['select 1 END', 'select 1 END'],
      ]) {
        expect(afterEnter(text, exactCase), text).toBe(after)
      }
      expect(list('select * from |', { of: exactCase }).map(item => item.insertText).slice(0, 2)).toEqual(['Film', 'film'])
      expect(list('select f.| from film f', { of: exactCase }).map(item => item.insertText)).toEqual(['dbo_id'])
      expect(list('select f.| from Film f', { of: exactCase }).map(item => item.insertText)).toEqual(['SalesId'])
      expect(list('select * from DBO.|', { of: exactCase })).toEqual([])
    })

    it('follows sortText for everything that begins with the typed letters', () => {
      for (const of of [anyCase, exactCase]) {
        const names = [...of.relations, ...of.functions].flatMap(({ name }) => [name, name.toLowerCase(), name.toUpperCase()])
        for (const typed of new Set(names.flatMap(name => Array.from(name, (_, end) => name.slice(0, end + 1))))) {
          for (const quote of ['', '[']) {
            const items = inEditorOrder(`select * from ${quote}${typed}|`, { of })
            const begins = items.map(({ label }) => label.toLowerCase().startsWith(typed.toLowerCase()))
            expect(begins.lastIndexOf(true), typed).toBe(begins.filter(Boolean).length - 1)
            const order = items.filter((_, index) => begins[index]).map(({ sortText }) => sortText.toLowerCase())
            expect(order, typed).toEqual([...order].sort())
          }
        }
      }
    })
  })

  it('offers the schema\'s objects, never columns, where an object is named', () => {
    const of: CompletionSchema = { ...schema, relations: [...schema.relations, { schema: 'dbo', name: 'stock', kind: 'table', columns: [int('Total')] }] }
    for (const text of ['select * from dbo.stock join stock.|', 'select * from stock s join stock.|', 'update stock set Total = 1 from stock.|']) {
      expect(inserts(text, { of }), text).toEqual(['Places'])
    }
    expect(inserts('select * from dbo.stock where stock.|', { of })).toEqual(['Total'])
    expect(inserts('select * from Customers c join c.|')).toEqual([])
    expect(inserts('select * from Customers.|')).toEqual([])
    expect(inserts('select * from dbo.Customers.|')).toEqual([])
  })

  it('offers a synonym where the object it stands for could be named', () => {
    const of: CompletionSchema = { ...schema, functions: [...schema.functions, { schema: 'dbo', name: 'Remote', kind: 'synonym' }] }
    for (const text of ['select * from |', 'delete from |', 'exec |', 'drop function |', 'exec dbo.|', 'update dbo.|']) {
      expect(inserts(text, { of }), text).toContain('Remote')
    }
    expect(inserts('select | from Customers', { of })).not.toContain('Remote')
    expect(list('select * from |', { of }).find(item => item.label === 'Remote')?.detail).toBe('dbo · synonym')
  })

  it('offers a schema\'s objects after FROM, also when a table has the schema\'s name', () => {
    const of: CompletionSchema = { ...schema, relations: [...schema.relations, { schema: 'dbo', name: 'sales', kind: 'table', columns: [int('Total')] }] }
    expect(inserts('select * from sales.|', { of })).toEqual(['[Order Items]'])
    expect(inserts('select sales.| from sales', { of })).toEqual(['Total'])
  })

  it('offers only the query\'s columns in an INSERT … SELECT', () => {
    expect(columns('insert into Customers (Id) select | from stock.Places')).toEqual(['PlaceId'])
  })

  it('shows the type of a column', () => {
    expect(list('select c.| from Customers c').map(item => item.detail)).toEqual(['int', 'nvarchar(40)', 'int'])
  })

  it('writes the alias before a column that two tables have', () => {
    expect(columns('select | from Customers c join [Order Items] o on 1 = 1')).toEqual(['c.Id', 'Name', '[Order]', 'o.Id', '[Item No]'])
    expect(columns('select | from Customers join sales.[Order Items] on 1 = 1')).toContain('[Order Items].Id')
  })

  it('offers the target\'s columns only, bare, in an INSERT\'s column list', () => {
    expect(inserts('insert into customers (id, |) select id from [Order Items]')).toEqual(['Id', 'Name', '[Order]'])
    expect(inserts('insert into unknown (|')).toEqual([])
  })

  it('reads three-part names of this database and offers nothing for another one', () => {
    expect(inserts('select * from shop.dbo.|')).toEqual(['Customers', 'CustomerList', 'AddOne'])
    expect(inserts('select * from shop.|')).toEqual(['dbo', 'sales', 'stock'])
    expect(inserts('select * from master.|')).toEqual([])
    expect(inserts('select * from master.dbo.|')).toEqual([])
    expect(columns('select | from shop.dbo.Customers')).toEqual(['Id', 'Name', '[Order]'])
    expect(columns('select | from other.dbo.Customers')).toEqual([])
  })

  it('offers what the text names itself', () => {
    expect(inserts('with recent as (select 1 a) select * from |')[0]).toBe('recent')
    expect(inserts('create table #t (a int); select * from |')[0]).toBe('#t')
    expect(inserts('declare @a int; select |')).toContain('@a')
    expect(inserts('declare @a int; select * from |')).not.toContain('@a')
    expect(inserts('declare @t table (a int); select * from @|').filter(name => name === '@t')).toEqual(['@t'])
  })

  it('opens on a space only with something to show', () => {
    expect(inserts('select * from |', { space: true })).toContain('Customers')
    expect(inserts('select |', { space: true })).toEqual([])
    expect(inserts('select | from Customers', { space: true })).toContain('Name')
    expect(inserts('select * from Customers |', { space: true })).toEqual([])
  })

  it('keeps the list of an open quoted name after a space in it', () => {
    expect(inserts('select * from [Order |', { space: true })).toContain('[Order Items]')
  })

  it('works without the schema: what the text names, and keywords', () => {
    expect(inserts('select * from |', { of: null })).toEqual([])
    expect(inserts('declare @a int; select |', { of: null })).toEqual(['@a'])
    expect(inserts('select c.| from Customers c', { of: null })).toEqual([])
  })
})
