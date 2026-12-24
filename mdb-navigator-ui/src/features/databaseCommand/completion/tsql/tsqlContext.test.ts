import { describe, expect, it } from 'vitest'
import { readTsql, type TsqlCursor } from './tsqlContext'

// The text with | where the cursor is.
function read(marked: string): TsqlCursor | null {
  const offset = marked.indexOf('|')
  return readTsql(marked.slice(0, offset) + marked.slice(offset + 1), offset)
}
const position = (marked: string) => read(marked)?.position ?? null
// database.schema.name alias, the parts that are there
const tables = (marked: string) => read(marked)?.tables.map(table =>
  [table.database, table.schema, table.name].filter(part => part !== null).join('.') + (table.alias === null ? '' : ` ${table.alias}`))

describe('what fits at the cursor', () => {
  it.each<[string, TsqlCursor['position'] | null]>([
    ['|', 'keyword'],
    ['sel|', 'keyword'],
    ['select |', 'expression'],
    ['select top (10) |', 'expression'],
    ['select distinct a, |', 'expression'],
    ['select distinct | from film', 'expression'],
    ['select distinct from |', 'source'],
    ['select * from a where b is distinct from |', 'expression'],
    ['select * from a where b is not distinct from |', 'expression'],
    ['select * |', 'afterName'],
    ['select a * |', 'expression'],
    ['select * from |', 'source'],
    ['select * from a, |', 'source'],
    ['select * from a join |', 'source'],
    ['select * from a cross apply |', 'source'],
    ['select * from a |', 'afterName'],
    ['select * from a as |', null],
    ['select a as |', null],
    ['select cast(a as |', 'keyword'],
    ['select * from a where |', 'expression'],
    ['select * from a where b = |', 'expression'],
    ['select * from a where b in (|', 'expression'],
    ['select * from a where b = 1 |', 'afterName'],
    ['select * from a order |', 'keyword'],
    ['select * from a order by b, |', 'expression'],
    ['select case when |', 'expression'],
    ['select case when 1 = 1 then 2 end |', 'afterName'],
    ['select null |', 'afterName'],
    ['select * from a where b is null |', 'afterName'],
    ['begin select 1 end |', 'keyword'],
    ['declare c cursor for select title from film |', 'afterName'],
    ['select count(|', 'expression'],
    ['update |', 'relation'],
    ['update a set |', 'expression'],
    ['update a set b = 1, |', 'expression'],
    ['insert |', 'relation'],
    ['insert into |', 'relation'],
    ['insert into a (|', 'insertColumn'],
    ['insert into dbo.a (b, |', 'insertColumn'],
    ['insert into a (b) values (|', 'expression'],
    ['delete from |', 'source'],
    ['merge into |', 'relation'],
    ['merge into a using |', 'source'],
    ['merge into a using b on a.x = b.x when not matched then insert (|', 'insertColumn'],
    ['exec |', 'procedure'],
    ['exec dbo.|', 'procedure'],
    ['exec p |', 'afterName'],
    ['exec @r = |', 'procedure'],
    ['execute @r = dbo.|', 'procedure'],
    ['exec p @a = |', 'expression'],
    ['drop procedure |', 'procedure'],
    ['drop function if exists |', 'function'],
    ['drop table |', 'relation'],
    ['drop table if exists |', 'relation'],
    ['alter table |', 'relation'],
    ['alter table a add |', null],
    ['alter table a add b int, |', null],
    ['alter table a add b |', 'keyword'],
    ['alter table a alter column |', 'expression'],
    ['truncate table |', 'relation'],
    ['create table |', null],
    ['create table a (|', null],
    ['create table a (b |', 'keyword'],
    ['declare |', null],
    ['declare @a |', 'keyword'],
    ['use |', null],
    ['set |', 'keyword'],
    ['with |', null],
    ['select * from a with |', 'expression'],
  ])('%s', (text, expected) => {
    expect(position(text)).toBe(expected)
  })

  it.each(["select 'a |", '-- a |', '/* a |', 'select 1|', 'select a1.5 + 2.|', 'select @@row|', 'select 1\ngo|', 'GO|'])(
    'offers nothing inside a comment, a string or a number, after @@ or after GO: %s', text => {
      expect(read(text)).toBeNull()
    })

  it('opens on a space after a word that introduces a name only', () => {
    expect(read('select * from |')?.opensOnSpace).toBe(true)
    expect(read('select * from a where |')?.opensOnSpace).toBe(true)
    expect(read('exec |')?.opensOnSpace).toBe(true)
    expect(read('insert |')?.opensOnSpace).toBe(false)
    expect(read('select * from a |')?.opensOnSpace).toBe(false)
    expect(read('select * from a b|')?.opensOnSpace).toBe(false)
  })
})

describe('the name being typed', () => {
  it('is replaced from its start, the quote included', () => {
    expect(read('select * from cu|')).toMatchObject({ typed: 'cu', quote: null, typedLength: 2, restLength: 0 })
    expect(read('select * from [Order I|')).toMatchObject({ typed: 'Order I', quote: '[', typedLength: 8, restLength: 0 })
    expect(read('select * from "Or|')).toMatchObject({ typed: 'Or', quote: '"', typedLength: 3 })
    expect(read('select @id|')).toMatchObject({ typed: '@id', typedLength: 3 })
  })

  it('is replaced up to the closing quote, also one the editor added', () => {
    expect(read('select * from [Or|]')).toMatchObject({ typedLength: 3, restLength: 1 })
    expect(read('select [Or|der Id] from t')).toMatchObject({ typedLength: 3, restLength: 7 })
    expect(tables('select [Or|der Id] from t')).toEqual(['t'])
  })

  it('does not take the rest of the line for the rest of an open name', () => {
    expect(read('select [Or| from t where a = [b]')).toMatchObject({ restLength: 0 })
  })

  it('reads the names before the dots', () => {
    expect(read('select a.|')?.dotted).toEqual(['a'])
    expect(read('select * from dbo.fi|')?.dotted).toEqual(['dbo'])
    expect(read('select * from [my db].dbo.|')?.dotted).toEqual(['my db', 'dbo'])
    expect(read('select * from sakila..|')?.dotted).toEqual(['sakila', ''])
    expect(read('select |')?.dotted).toBeNull()
  })
})

describe('the keywords', () => {
  it('follow the case of the typed word', () => {
    expect(read('sel|')?.keywords).toContain('select')
    expect(read('SEL|')?.keywords).toContain('SELECT')
    expect(read('|')?.keywords).toContain('SELECT')
  })

  it('after a name are those the typed word begins, from two letters on', () => {
    expect(read('select * from a w|')?.keywords).toEqual([])
    expect(read('select * from a wh|')?.keywords).toEqual(['when', 'where', 'while'])
    expect(read('select * from a x1|')?.keywords).toEqual([])
    expect(read('select case when 1 = 1 then 2 end t|')?.keywords).toEqual([])
    expect(read('select null n|')?.keywords).toEqual([])
    expect(read('declare c cursor for select title from film f|')?.keywords).toEqual([])
    expect(read('select * from a |')?.keywords).toContain('WHERE')
  })

  it('are left out after a dot, inside a quote and where only a name fits', () => {
    expect(read('select a.|')?.keywords).toEqual([])
    expect(read('select [a|')?.keywords).toEqual([])
    expect(read('select * from |')?.keywords).toEqual([])
    expect(read('insert |')?.keywords).toContain('INTO')
  })
})

describe('the tables of the statement', () => {
  it.each<[string, string[]]>([
    ['select | from film', ['film']],
    ['select | from dbo.film f, actor as a', ['dbo.film f', 'actor a']],
    ['select | from film f join sales.[Order Items] o on 1 = 1', ['film f', 'sales.Order Items o']],
    ['select | from sakila..film', ['sakila.film']],
    ['select | from film with (nolock) where 1 = 1', ['film']],
    ['select | from film f with (nolock), actor a', ['film f', 'actor a']],
    // A linked server's table isn't known here.
    ['select | from srv.db.dbo.t', []],
    ['select * from film | where 1 = 1', ['film']],
    ['select * from film where |', ['film']],
    // Tables of a subquery count too, as for PostgreSQL.
    ['select | from film where id in (select id from actor)', ['film', 'actor']],
    ['select x.| from (select * from film) x', ['film']],
    ['select * from film union select | from actor', ['film', 'actor']],
    ['select * from a where b is distinct from |', ['a']],
    ['update f set | from film f', ['film f']],
    ['delete f from film f where |', ['film f']],
    ['merge into film f using actor a on |', ['film f', 'actor a']],
    ['with c as (select * from film) select | from c', ['film']],
    ['insert into film (id) select | from actor', ['actor']],
    ['insert into film (id) select | from film', ['film']],
    ['select distinct | from film', ['film']],
    // Not a table yet: a schema, or a table still being named.
    ['select * from sales.|', []],
    ['select * from film join sales.o|', ['film']],
  ])('%s', (text, expected) => {
    expect(tables(text)).toEqual(expected)
  })

  it('are only those of the statement around the cursor, with or without semicolons', () => {
    expect(tables('select * from a;\nselect | from b;\nselect * from c')).toEqual(['b'])
    expect(tables('select * from a\nselect | from b\nselect * from c')).toEqual(['b'])
    expect(tables('select * from a\ngo\nselect | from b\ngo\nselect * from c')).toEqual(['b'])
    expect(tables('select * from a where |\nupdate b set x = 1')).toEqual(['a'])
    expect(tables('if exists (select * from a) delete from b where |')).toEqual(['b'])
    expect(tables('create procedure p as begin select | from a end')).toEqual(['a'])
  })

  it('are not mixed up by CASE … END and ON DELETE CASCADE', () => {
    expect(tables('select case when 1 = 1 then 2 else 3 end, | from a')).toEqual(['a'])
    expect(position('create table a (b int references c (d) on delete cascade, |')).toBeNull()
  })
})

describe('the changed table', () => {
  it.each<[string, string | undefined]>([
    ['insert into dbo.film (|', 'film'],
    ['insert film (|', 'film'],
    ['insert into film (id, |) select id from actor', 'film'],
    ['update film set |', 'film'],
    ['update f set | from film f', 'film'],
    ['delete from film where |', 'film'],
    ['merge film as f using actor a on 1 = 1 when not matched then insert (|', 'film'],
    ['select | from film', undefined],
  ])('%s', (text, expected) => {
    expect(read(text)?.target?.name).toBe(expected)
  })

  it('is what inserted and deleted stand for', () => {
    expect(tables('update film set a = 1 output inserted.| where 1 = 1')?.[0]).toBe('film inserted')
    expect(tables('delete film output deleted.|')?.[0]).toBe('film deleted')
    expect(tables('insert into film (id) output inserted.| select id from actor')).toEqual(['film inserted', 'actor'])
  })
})

describe('names the text makes itself', () => {
  const names = (marked: string) => read(marked)?.localNames.map(local => local.name)

  it('are the CTEs of the statement', () => {
    expect(names('with a as (select 1 x), [b c] (y) as (select 2) select * from |')).toEqual(['a', 'b c'])
    expect(names('with a as (select 1 x) select * from a; select * from |')).toEqual([])
  })

  it('have no columns after a dot, also when a table has the name', () => {
    expect(read('with Film as (select 1 a) select Film.| from Film')).toBeNull()
    expect(read('with Film as (select 1 a) select Film.|')).toBeNull()
    expect(read('with recent as (select 1 a) select Film.| from recent Film')).toBeNull()
    expect(position('with Film as (select 1 a) select f.| from dbo.Film f')).toBe('expression')
    expect(position('with Film as (select 1 a) select Film.| from dbo.Film')).toBe('expression')
    expect(position('with sales as (select 1 a) select * from sales.|')).toBe('source')
  })

  it('are the temporary tables of the whole script and the table variables of the batch', () => {
    expect(names('create table #t (a int)\ngo\nselect * from |')).toEqual(['#t'])
    expect(names('declare @t table (a int)\nselect * from |')).toEqual(['@t'])
    expect(names('declare @t table (a int)\ngo\nselect * from |')).toEqual([])
  })

  it('are the aliases after UPDATE and DELETE', () => {
    expect(names('update | from film f')).toEqual(['f'])
    expect(names('delete | from film f')).toEqual(['f'])
    expect(names('select * from film f join |')).toEqual([])
  })

  it('are the variables of the batch, once each', () => {
    expect(read('declare @a int, @b int; set @A = 1; select |')?.variables).toEqual(['@a', '@b'])
    expect(read('declare @a int\ngo\nselect |')?.variables).toEqual([])
    expect(read('select @@rowcount, |')?.variables).toEqual([])
  })
})

describe('long and odd texts', () => {
  it('reads only the part around the cursor of a very long script', () => {
    const rows = "insert into filler values (1, 'some text');\n".repeat(100_000)
    const text = `${rows}select  from film`
    const cursor = readTsql(text, text.length - ' from film'.length)
    expect(cursor?.tables.map(table => table.name)).toEqual(['film'])
  })

  it('never throws, wherever the cursor stands', () => {
    const script = `declare @t table (a int); with c as (select top (5) * from dbo.[x y] with (nolock)) merge into t as u
      using c on u.a = c.a when matched then update set a = case when 1 = 1 then 2 end output inserted.a, deleted.[b];
      GO 3\ncreate or alter procedure p @a int = 1 as begin try exec q @a, 'x''y' /* /* */ */ end try begin catch throw end catch`
    for (let offset = 0; offset <= script.length; offset++) {
      expect(() => readTsql(script, offset)).not.toThrow()
      expect(() => readTsql(script.slice(0, offset), offset)).not.toThrow()
    }
  })
})
