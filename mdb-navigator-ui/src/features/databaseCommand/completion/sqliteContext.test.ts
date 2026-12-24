import { describe, expect, it } from 'vitest'
import { readSqlite, type SqliteCursor } from './sqliteContext'

// The text with | where the cursor is.
function read(marked: string): SqliteCursor | null {
  const offset = marked.indexOf('|')
  return readSqlite(marked.slice(0, offset) + marked.slice(offset + 1), offset)
}
const position = (marked: string) => read(marked)?.position ?? null
const named = (table: { schema: string | null; name: string; alias: string | null }) =>
  (table.schema === null ? '' : `${table.schema}.`) + table.name + (table.alias === null ? '' : ` ${table.alias}`)
const tables = (marked: string) => read(marked)?.tables.map(named)
const own = (marked: string) => {
  const cursor = read(marked)
  return cursor?.position === 'ownColumn' ? cursor.own && named(cursor.own) : cursor?.position
}

const TRIGGER = 'create trigger r after update of a on film for each row when new.a > 1 begin '

describe('what fits at the cursor', () => {
  it.each<[string, SqliteCursor['position'] | null]>([
    ['|', 'keyword'],
    ['sel|', 'keyword'],
    ['explain |', 'keyword'],
    ['explain query plan |', 'keyword'],
    ['explain query plan select |', 'expression'],
    ['select |', 'expression'],
    ['select distinct a, |', 'expression'],
    ['select distinct from |', 'source'],
    ['select * from a where b is distinct from |', 'expression'],
    ['select * |', 'afterName'],
    ['select count(*|', 'afterName'],
    ['select a * |', 'expression'],
    ['select key |', 'afterName'],
    ['select * from |', 'source'],
    ['select * from a, |', 'source'],
    ['select * from a join b on a.x = b.x, |', 'source'],
    ['select * from a left join |', 'source'],
    ['select * from a natural |', 'keyword'],
    ['select * from a join b using (|', 'joinColumn'],
    ['select * from a join b using (x, |', 'joinColumn'],
    ['select * from a |', 'afterName'],
    ['select * from "a"|', 'afterName'],
    ['select * from a as |', null],
    ['select a as |', null],
    ['select cast(a as |', 'keyword'],
    ['select * from a where |', 'expression'],
    ['select * from a where b glob |', 'expression'],
    ['select * from a where b in (|', 'expression'],
    ['select * from a where b = 1 |', 'afterName'],
    ['select * from a where b isnull |', 'afterName'],
    ['select * from a order |', 'keyword'],
    ['select * from a order by b, |', 'expression'],
    ['select * from a order by b limit |', 'expression'],
    ['select a from b union |', 'keyword'],
    ['select a from b union all |', 'keyword'],
    ['select sum(a) over (partition |', 'keyword'],
    ['select case when a then b end |', 'afterName'],
    ['select a collate |', null],
    ['with |', null],
    ['with recursive |', null],
    ['with a as (select 1), |', null],
    ['with a(|', null],
    ['with a as (|', 'expression'],
    ['with a as (select 1) |', 'afterName'],
    ['insert |', 'keyword'],
    ['insert or |', 'keyword'],
    ['insert or replace |', 'keyword'],
    ['replace |', 'keyword'],
    ['insert into |', 'relation'],
    ['insert into a (|', 'ownColumn'],
    ['insert into main.a (b, |', 'ownColumn'],
    ['insert into a (b) |', 'afterName'],
    ['insert into a values (|', 'expression'],
    ['insert into a values (1) on conflict |', 'keyword'],
    ['insert into a values (1) on conflict (|', 'ownColumn'],
    ['insert into a values (1) on conflict do |', 'keyword'],
    ['insert into a values (1) on conflict do update |', 'keyword'],
    ['insert into a values (1) on conflict do update set |', 'ownColumn'],
    ['insert into a values (1) returning |', 'expression'],
    ['update |', 'relation'],
    ['update or |', 'keyword'],
    ['update or ignore |', 'relation'],
    ['update a set |', 'ownColumn'],
    ['update a set b = |', 'expression'],
    ['update a set b = 1, |', 'ownColumn'],
    ['update a set (b, |', 'ownColumn'],
    ['delete |', 'keyword'],
    ['delete from |', 'relation'],
    ['create |', 'keyword'],
    ['create unique |', 'keyword'],
    ['create table |', null],
    ['create table if not exists |', null],
    ['create table a (|', null],
    ['create table a (b |', 'keyword'],
    ['create table a (b int, |', null],
    ['create table a (b int references |', 'relation'],
    ['create table a (b int references c(|', 'ownColumn'],
    ['create table a (b int references c on delete |', 'keyword'],
    ['create table a (b int references c on delete set |', 'keyword'],
    ['create table a (b int check (|', 'expression'],
    ['create table a (b int, primary key (|', null],
    ['create temp view a as |', 'keyword'],
    ['create temp view a as select |', 'expression'],
    ['create temp view a as select b as |', null],
    ['create index i on |', 'relation'],
    ['create index i on a (|', 'expression'],
    ['create index i on a (b, |', 'expression'],
    ['create index i on a (b) where |', 'expression'],
    ['alter table |', 'relation'],
    ['alter table a |', 'keyword'],
    ['alter table a rename column |', 'ownColumn'],
    ['alter table a rename b to |', null],
    ['alter table a drop column |', 'ownColumn'],
    ['alter table a add |', 'keyword'],
    ['alter table a add column |', null],
    ['drop table |', 'relation'],
    ['drop table if |', 'keyword'],
    ['drop table if exists |', 'relation'],
    ['drop view |', 'relation'],
    ['drop index |', null],
    ['create trigger r |', 'keyword'],
    ['create trigger r after |', 'keyword'],
    ['create trigger r instead of |', 'keyword'],
    ['create trigger r after update of |', 'ownColumn'],
    ['create trigger r after insert on |', 'relation'],
    ['create trigger r after insert on a when |', 'expression'],
    [`${TRIGGER}|`, 'keyword'],
    [`${TRIGGER}select 1; |`, 'keyword'],
    [`${TRIGGER}select 1; end; select |`, 'expression'],
    ['pragma |', null],
    ['pragma table_info(|', 'relation'],
    ['analyze |', 'relation'],
    ['savepoint |', null],
    ['begin |', 'keyword'],
    ['select 1; |', 'keyword'],
    // Nothing is offered inside these.
    ["select 'a|", null],
    ["select x'0|", null],
    ['-- a|', null],
    ['/* a|', null],
    ['select 12|', null],
    ['select :a|', null],
    ['select ?1|', null],
  ])('%s: %s', (text, expected) => {
    expect(position(text)).toBe(expected)
  })
})

describe('the tables of the statement', () => {
  it.each<[string, string[]]>([
    ['select | from film', ['film']],
    ['select | from main.film f, "Order Items" as i left join lang on 1', ['main.film f', 'Order Items i', 'lang']],
    ['select | from a join b on a.x = b.x, c', ['a', 'b', 'c']],
    ['select | from a, json_each(a.b, 1) j', ['a', 'json_each j']],
    ['select | from a where b is not distinct from c', ['a']],
    ['select | from a where b in (select c from d)', ['a', 'd']],
    ['select | from (select b from a) x, c', ['a', 'c']],
    // Tables joined in brackets.
    ['select * from (film f join actor a on f.|)', ['film f', 'actor a']],
    ['select | from a, ((main.b as x, c) left join (d) on x.y in (1, z)) join (e natural join f) on 1, g', ['a', 'main.b x', 'c', 'd', 'e', 'f', 'g']],
    ['select | from a join ((select b from c) x, d) on 1', ['a', 'c', 'd']],
    ['select | from a where b is distinct from (c)', ['a']],
    ['select | from a, json_each((b), c) j, d where (e, f) = (1, 2)', ['a', 'json_each j', 'd']],
    ['select 1 from z; select | from a; select 1 from y', ['a']],
    ['with a as (select 1), b(x) as materialized (select 2 from c) select | from a, b, d', ['c', 'd']],
    ['update film as f set x = | from lang', ['film f', 'lang']],
    ['update or ignore film set x = |', ['film']],
    ['delete from film where |', ['film']],
    ['delete from film where a in (select b from c) returning |', ['film']],
    ['insert into film select | from lang', ['lang']],
    ['insert into film select a from lang returning |', ['film']],
    ['insert into film as f values (1) on conflict do update set a = |', ['film f']],
    ['create index i on film (|)', ['film']],
    ['create temp table t(x); select | from t, film', ['film']],
    ['explain query plan select | from film', ['film']],
    // The cursor stands before the next word, which isn't the alias.
    ['select * from film |\nx', ['film']],
  ])('%s', (text, expected) => {
    expect(tables(text)).toEqual(expected)
  })

  it("knows what a trigger's body reads and changes, statement by statement", () => {
    expect(tables(`${TRIGGER}update a set b = |; delete from c; end;`)).toEqual(['a'])
    expect(tables(`${TRIGGER}update a set b = 1; delete from c where |; end; select 1 from d`)).toEqual(['c'])
    expect(tables(`${TRIGGER}update a set b = 1; end; select | from d`)).toEqual(['d'])
  })
})

describe('the table whose column fits', () => {
  it.each<[string, string | null]>([
    ['insert into film (|)', 'film'],
    ['update film as f set |', 'film'],
    ['update film set a = 1, |', 'film'],
    ['insert into film values (1) on conflict (|)', 'film'],
    ['insert into film values (1) on conflict do update set |', 'film'],
    ['alter table film rename column |', 'film'],
    ['create table a (b int references lang (|))', 'lang'],
    ['create table a (b int, foreign key (b) references lang (c, |))', 'lang'],
    ['create trigger r update of | on film begin', 'film'],
    ['create trigger r update of a, | on main.film begin', 'main.film'],
    ['create trigger r update of |', null],
    [`${TRIGGER}insert into log (|); end`, 'log'],
    // Its columns aren't known.
    ['create temp table t(x); insert into t (|)', null],
  ])('%s', (text, expected) => {
    expect(own(text)).toBe(expected)
  })
})

describe('the rows with a name', () => {
  const rows = (marked: string) => read(marked)?.rows.map(({ name }) => name)

  it('are those the trigger has', () => {
    expect(rows(`${TRIGGER}update a set b = |`)).toEqual(['new', 'old'])
    expect(rows('create trigger r after insert on film begin select |')).toEqual(['new'])
    expect(rows('create trigger r delete on film when |')).toEqual(['old'])
    expect(rows(`${TRIGGER}select 1; end; select |`)).toEqual([])
    expect(rows('insert into film values (1) on conflict do update set a = |')).toEqual(['excluded'])
  })

  it("have the columns of the row's table", () => {
    expect(tables(`${TRIGGER}update a set b = new.|`)).toEqual(['film new'])
    expect(tables('create trigger r delete on film when OLD.|')).toEqual(['film OLD'])
    expect(tables('insert into film select 1 on conflict do update set a = excluded.|')).toEqual(['film excluded'])
  })
})

describe('the names of the text', () => {
  it('are offered as tables', () => {
    expect(read('with a as (select 1), b as (select 2) select * from |')?.localTables.map(({ name }) => name)).toEqual(['a', 'b'])
    expect(read('create temp table if not exists temp.T1(x); create temporary view v2 as select 1; select * from |')?.localTables.map(({ name }) => name)).toEqual(['T1', 'v2'])
  })

  it("offer nothing after their dot: their columns aren't known", () => {
    expect(read('with film as (select 1) select film.| from film')).toBeNull()
    expect(read('with a as (select 1) select x.| from a x')).toBeNull()
    expect(read('create temp table t(x); select t.| from t')).toBeNull()
  })
})

describe('the name being typed', () => {
  it('is what a completion replaces, from its quote to its end', () => {
    expect(read('select fi| from film')).toMatchObject({ typed: 'fi', quote: null, typedLength: 2, restLength: 0 })
    expect(read('select "fi|lm" from film')).toMatchObject({ typed: 'fi', quote: '"', typedLength: 3, restLength: 3 })
    expect(read('select [|]')).toMatchObject({ typed: '', quote: '[', typedLength: 1, restLength: 1 })
    expect(read('select `a b|')).toMatchObject({ typed: 'a b', quote: '`', typedLength: 4, restLength: 0 })
  })

  it('has the names before its dots', () => {
    expect(read('select f.|')?.dotted).toEqual(['f'])
    expect(read('select main."a b".c|')?.dotted).toEqual(['main', 'a b'])
    expect(read('select a|')?.dotted).toBeNull()
  })

  it("isn't a table of the statement yet", () => {
    expect(tables('select * from main.|')).toEqual([])
  })
})

describe('the keywords', () => {
  it('have the case of the typed word', () => {
    expect(read('sel|')?.keywords).toContain('select')
    expect(read('SEL|')?.keywords).toContain('SELECT')
    expect(read('|')?.keywords).toContain('SELECT')
  })

  it('follow a name only from two letters on', () => {
    expect(read('select * from film f|')?.keywords).toEqual([])
    expect(read('select * from film wh|')?.keywords).toEqual(['where'])
    expect(read('select * from film |')?.keywords).toContain('WHERE')
  })

  // What is typed after a table is most often its alias.
  it.each<[string, string[]]>([
    ['select * from film fi|', []],
    ['select * from film as f pr|', []],
    ['select * from (select 1) fi|', []],
    ['select * from a, (select 1) fi|', []],
    ["select * from json_each('[]') ov|", []],
    ['select * from a join film de|', []],
    ['select * from film or|', ['order']],
    ['select * from film f or|', ['order']],
    ['insert into film de|', ['default']],
    ['insert into film (a) va|', ['values']],
    ['update film se|', ['set']],
    ['delete from film wh|', ['where']],
    ['select a from film where a or|', ['order', 'or']],
    ['select a fi|', []],
    ['select count(*) fi|', ['filter']],
    ['select count(*) ov|', ['over']],
    ['select a, (b) ov|', ['over']],
    ['insert into film values (1) on conflict (a) do|', ['do']],
    ['select sum(a) over (partition by b ro|', ['row', 'rows']],
    ['select sum(a) over (order by b rows 1 pr|', ['preceding']],
    ['select sum(a) over (order by b rows un|', ['union', 'unbounded']],
    ['select 1 from a window w as (partition by b), x as (order by c gr|', ['group', 'groups']],
    ['with a as (select b gr|', ['group']],
    ['select sum(a) over (order by b) pr|', []],
  ])('fit what they follow: %s', (text, expected) => {
    expect(read(text)?.keywords).toEqual(expected)
  })

  it.each<[string, boolean]>([
    ['create table a (b |', true],
    ['create table if not exists main.a (b int, "c d" |', true],
    ['create table a (b int |', false],
    ['create table a (b int, primary |', false],
    ['create table a (b int references c (d) |', false],
    ['alter table a add b |', true],
    ['alter table a add column b |', true],
    ['alter table a add |', false],
    ['alter table a |', false],
    ['select cast(a as |', true],
    ['create view v as select cast(a as |', true],
    ['create view a as |', false],
    ['create index i on a (b |', false],
    ['|', false],
  ])('begin with the types where one fits: %s', (text, expected) => {
    expect(read(text)?.typesFirst).toBe(expected)
  })

  it('are left out where a name must stand', () => {
    expect(read('select * from |')?.keywords).toEqual([])
    expect(read('select f.|')?.keywords).toEqual([])
    expect(read('select "|')?.keywords).toEqual([])
  })
})

it('a typed space opens the list where a name fits', () => {
  expect(['select * from |', 'select |', 'update a set |', 'drop table |'].map(text => read(text)?.opensOnSpace)).toEqual([true, true, true, true])
  expect(['select a |', 'select * from a order |', 'delete |', 'select a, |'].map(text => read(text)?.opensOnSpace)).toEqual([false, false, false, false])
})

it('reads a script of a million characters in time', () => {
  const script = "insert into film (title) values ('it''s');\n".repeat(25_000)
  const start = performance.now()
  expect(readSqlite(`${script}select  from film`, script.length + 7)?.tables.map(named)).toEqual(['film'])
  expect(performance.now() - start).toBeLessThan(1000)
})
