import { describe, expect, it } from 'vitest'
import { readOracle, type OracleCursor } from './oracleContext'

// The text with | where the cursor is.
function read(marked: string): OracleCursor | null {
  const offset = marked.indexOf('|')
  return readOracle(marked.slice(0, offset) + marked.slice(offset + 1), offset)
}
const position = (marked: string) => read(marked)?.position ?? null
const named = (table: { schema: string | null; name: string; alias: string | null }) =>
  (table.schema === null ? '' : `${table.schema}.`) + table.name + (table.alias === null ? '' : ` ${table.alias}`)
const tables = (marked: string) => read(marked)?.tables.map(named)
const own = (marked: string) => {
  const cursor = read(marked)
  return cursor?.position === 'ownColumn' ? cursor.own && named(cursor.own) : cursor?.position
}

const PROCEDURE = 'create or replace procedure p (a in number, b film.title%type) is\n  v number; c "My Var"; cursor cur is select 1 from dual;\nbegin\n  '
const TRIGGER = 'create or replace trigger r before update of a on film for each row when (new.a > 1)\nbegin\n  '

describe('what fits at the cursor', () => {
  it.each<[string, OracleCursor['position'] | null]>([
    ['|', 'keyword'],
    ['sel|', 'keyword'],
    ['select |', 'expression'],
    ['select distinct a, |', 'expression'],
    ['select * |', 'afterName'],
    ['select count(*|', 'afterName'],
    ['select a * |', 'expression'],
    ['select a + |', 'expression'],
    ['select /*+ full(f) */ |', 'expression'],
    ['select case |', 'expression'],
    ['select case when a then b end |', 'afterName'],
    ['select a as |', null],
    ['select cast(a as |', 'type'],
    ['select extract(year from |', 'expression'],
    ["select trim(both 'x' from |", 'expression'],
    ['select a into |', 'variable'],
    ['select * from |', 'source'],
    ['select * from a, |', 'source'],
    ['select * from a left join |', 'source'],
    ['select * from a natural |', 'keyword'],
    ['select * from a join b using (|', 'joinColumn'],
    ['select * from a |', 'afterName'],
    ['select * from a@|', null],
    ['select * from a where |', 'expression'],
    ['select * from a where b in (|', 'expression'],
    ['select * from a where b is |', 'keyword'],
    ['select * from a where b is not |', 'keyword'],
    ['select * from a where b = 1 |', 'afterName'],
    ['select * from a where b = sysdate |', 'afterName'],
    ['select * from a order |', 'keyword'],
    ['select * from a order by b, |', 'expression'],
    ['select * from a connect by prior |', 'expression'],
    ['select * from a start with |', 'expression'],
    ['select * from a fetch |', 'keyword'],
    ['select * from a fetch first 10 rows |', 'afterName'],
    ['select * from a for |', 'keyword'],
    ['select a from b minus |', 'keyword'],
    ['select a from b union all |', 'keyword'],
    ['with |', null],
    ['with a as (select 1 from dual), |', null],
    ['with a(|', null],
    ['with a as (|', 'expression'],
    ['insert |', 'keyword'],
    ['insert into |', 'relation'],
    ['insert into a (|', 'ownColumn'],
    ['insert into s.a (b, |', 'ownColumn'],
    ['insert into a values (|', 'expression'],
    ['insert into a values (1, |', 'expression'],
    ['insert into a values (1) returning b into |', 'variable'],
    ['insert all into a (b) values (1) into |', 'relation'],
    ['update |', 'relation'],
    ['update a set |', 'ownColumn'],
    ['update a set b = |', 'expression'],
    ['update a set b = 1, |', 'ownColumn'],
    ['update a set (b, |', 'ownColumn'],
    ['delete |', 'relation'],
    ['delete from |', 'relation'],
    ['merge |', 'keyword'],
    ['merge into |', 'relation'],
    ['merge into a using |', 'source'],
    ['merge into a using b on (|', 'expression'],
    ['merge into a using b on (a.x = b.x) when matched then |', 'expression'],
    ['merge into a using b on (a.x = b.x) when matched then update |', 'keyword'],
    ['merge into a using b on (a.x = b.x) when matched then update set |', 'ownColumn'],
    ['merge into a using b on (a.x = b.x) when not matched then insert (|', 'ownColumn'],
    ['merge into a using b on (a.x = b.x) when not matched then insert (x) values (|', 'expression'],
    ['create |', 'keyword'],
    ['create or |', 'keyword'],
    ['create table |', null],
    ['create table a (|', null],
    ['create table a (b |', 'type'],
    ['create table a (b number, c |', 'type'],
    ['create table a (b varchar2(|', null],
    ['create table a (b number references |', 'relation'],
    ['create table a (b number references c (|', 'ownColumn'],
    ['create table a (b number, primary key (|', null],
    ['create view a as |', 'keyword'],
    ['create or replace view a as select |', 'expression'],
    ['create index i on |', 'relation'],
    ['create index i on a (|', 'expression'],
    ['alter table |', 'relation'],
    ['alter table a |', 'keyword'],
    ['alter table a add |', 'keyword'],
    ['alter table a add b |', 'type'],
    ['alter table a add constraint c primary key (|', 'ownColumn'],
    ['alter table a drop column |', 'ownColumn'],
    ['alter table a modify |', 'ownColumn'],
    ['drop table |', 'relation'],
    ['truncate table |', 'relation'],
    ['drop view |', 'relation'],
    ['drop procedure |', 'procedure'],
    ['drop function |', 'function'],
    ['drop package |', 'package'],
    ['drop package body |', 'package'],
    ['drop index |', null],
    ['comment on |', 'keyword'],
    ['comment on column |', 'relation'],
    ['grant select on |', 'object'],
    ['explain plan for |', 'keyword'],
    ['exec |', 'call'],
    ['call |', 'call'],
    ['exec v := |', 'expression'],
    ['select 1 from dual; |', 'keyword'],
    ['set serveroutput on\n|', 'keyword'],
    ['exec p\n|', 'keyword'],
    // Nothing is offered inside these.
    ["select 'a|", null],
    ["select q'[a]|", null],
    ['-- a|', null],
    ['prompt a|', null],
    ['rem a|', null],
    ['select 12|', null],
    ['select :a|', null],
    ['select 1 from dual\n/|', null],
    ['alter table a add (|', null],
    ['alter table a add (b number, c|', null],
    ['insert into a x (|', 'ownColumn'],
    ['insert into a x (b, |', 'ownColumn'],
    ['select type |', 'afterName'],
    ['select x.type |', 'afterName'],
    ['drop type |', null],
  ])('%s: %s', (text, expected) => {
    expect(position(text)).toBe(expected)
  })

  it.each<[string, OracleCursor['position'] | null]>([
    ['begin |', 'call'],
    ['begin p; |', 'call'],
    ['begin if a then |', 'call'],
    ['begin if a then b; elsif |', 'expression'],
    ['begin if a then b; else |', 'call'],
    ['begin case a when 1 then |', 'call'],
    ['begin case a when 1 then b; when 2 then |', 'call'],
    ['begin v := case a when 1 then |', 'expression'],
    ['begin for |', null],
    ['begin for i in |', 'expression'],
    ['begin for i in 1..10 loop |', 'call'],
    ['begin for i in (select |', 'expression'],
    ['begin <<again>> |', 'call'],
    ['begin null; exception |', 'call'],
    ['begin null; exception when others then |', 'call'],
    ['begin v := |', 'expression'],
    ['begin open |', 'variable'],
    ['begin fetch c into |', 'variable'],
    ['begin open c for |', 'keyword'],
    ['begin execute |', 'keyword'],
    ['begin execute immediate |', 'expression'],
    ['begin return |', 'expression'],
    ['begin update |', 'relation'],
    ['begin null; end; |', 'keyword'],
    ['begin null; end;\n/\n|', 'keyword'],
    ['declare |', 'declaration'],
    ['declare v |', 'type'],
    ['declare v constant |', 'type'],
    ['declare v film.title%|', 'attribute'],
    ['declare v film.title%type |', 'afterName'],
    ['declare v number := |', 'expression'],
    ['declare v number; |', 'declaration'],
    ['declare cursor c is |', 'keyword'],
    ['declare cursor c is sel|', 'keyword'],
    ['create package a is cursor c is |', 'keyword'],
    ['declare cursor c is select |', 'expression'],
    ['declare type t is record (a |', 'type'],
    ['declare type t is table of |', 'type'],
    ['create procedure |', null],
    ['create procedure p |', 'afterName'],
    ['create procedure p (|', null],
    ['create procedure p (a |', 'type'],
    ['create procedure p (a in |', 'type'],
    ['create procedure p (a number, |', null],
    ['create function f return |', 'type'],
    ['create or replace procedure p is |', 'declaration'],
    [`${PROCEDURE}|`, 'call'],
    ['create or replace package a is procedure b; |', 'declaration'],
    ['create or replace package body a is procedure b is begin c; end; |', 'declaration'],
    ['create or replace package body a is procedure b is begin c; |', 'call'],
    ['create trigger r before |', 'keyword'],
    ['create trigger r before update of |', 'ownColumn'],
    ['create trigger r before update of a, |', 'ownColumn'],
    ['create trigger r before insert on |', 'relation'],
    [`${TRIGGER}|`, 'call'],
  ])('in PL/SQL, %s: %s', (text, expected) => {
    expect(position(text)).toBe(expected)
  })
})

describe('the tables of the statement', () => {
  it.each<[string, string[]]>([
    ['select | from film', ['FILM']],
    ['select | from "film" F, "s x".b as i left join lang on 1 = 1', ['film F', 's x.B I', 'LANG']],
    ['select | from a join b on a.x = b.x, c', ['A', 'B', 'C']],
    ['select | from a where b in (select c from d)', ['A', 'D']],
    ['select | from (select b from a) x, c', ['A', 'C']],
    ['select | from (film f join actor a on f.x = a.x)', ['FILM F', 'ACTOR A']],
    ['select extract(year from d), | from film', ['FILM']],
    ['select | from film partition (p1) f, table(rentals.all_of(1)) t, far@link', ['FILM F']],
    ['select a into v from film where |', ['FILM']],
    ['select 1 from z; select | from a; select 1 from y', ['A']],
    ['select 1 from z\n/\nselect | from a\n/\nselect 1 from y', ['A']],
    ['with a as (select 1 from c) select | from a, d', ['C', 'D']],
    ['update film f set x = |', ['FILM F']],
    ['update film |\nset a = 1', ['FILM']],
    ['update film f set (|\nset', ['FILM F']],
    ['delete film f where |', ['FILM F']],
    ['delete from film where |', ['FILM']],
    ['insert into film select | from lang', ['LANG']],
    ['insert into film values (1) returning |', ['FILM']],
    ['merge into film f using lang l on (|)', ['FILM F', 'LANG L']],
    ['create index i on film (|)', ['FILM']],
    ['create view v as select | from film', ['FILM']],
    // The cursor stands before the next word, which isn't the alias.
    ['select * from film |\nx', ['FILM']],
  ])('%s', (text, expected) => {
    expect(tables(text)).toEqual(expected)
  })

  it('in a block are those of its own statement', () => {
    expect(tables(`${PROCEDURE}update a set b = |; delete from c; end;`)).toEqual(['A'])
    expect(tables('begin if x then update a set b = |; else delete from c; end if; end;')).toEqual(['A'])
    expect(tables('begin forall i in 1..2 update a set b = |; end;')).toEqual(['A'])
    expect(tables('begin for r in (select | from a) loop delete from c; end loop; end;')).toEqual(['A'])
    expect(tables('declare cursor c is select | from a; begin delete from d; end;')).toEqual(['A'])
    expect(tables('begin delete from c; end;\n/\nselect | from a')).toEqual(['A'])
  })

  it("are the trigger's behind :new and :old", () => {
    expect(tables(`${TRIGGER}x := :new.|; end;`)).toEqual(['FILM :NEW'])
    expect(tables(`${TRIGGER}update a set b = :Old.|; end;`)).toEqual(['FILM :OLD'])
    expect(read('begin x := :new.|; end;')).toBeNull()
  })

  it("are the trigger's in every section of a compound trigger", () => {
    const start = 'create trigger r for insert on film compound trigger\n'
    expect(tables(`${start}before each row is begin x := :new.|`)).toEqual(['FILM :NEW'])
    expect(tables(`${start}before statement is begin null; end before statement; before each row is begin x := :new.|`)).toEqual(['FILM :NEW'])
    expect(tables(`${start}v number; after each row is w number; begin x := :new.|`)).toEqual(['FILM :NEW'])
    expect(tables(`${start}before statement is begin null; end before statement; end r;\n/\nselect | from a`)).toEqual(['A'])
  })
})

describe('the table whose column fits', () => {
  it.each<[string, string | null]>([
    ['insert into film (|)', 'FILM'],
    ['insert all into a (b) values (1) into film (|)', 'FILM'],
    ['update film f set |', 'FILM'],
    ['merge into film f using lang l on (1 = 1) when matched then update set |', 'FILM'],
    ['merge into film f using lang l on (1 = 1) when not matched then insert (|)', 'FILM'],
    ['alter table film drop column |', 'FILM'],
    ['create table a (b number references lang (|))', 'LANG'],
    ['create trigger r before update of | on film begin', 'FILM'],
    [`${TRIGGER}insert into log (|); end;`, 'LOG'],
  ])('%s', (text, expected) => {
    expect(own(text)).toBe(expected)
  })
})

describe('the names of the text', () => {
  it('are its CTEs, as they are written', () => {
    expect(read('with a as (select 1 from dual), "b" as (select 2 from a) select * from |')?.ctes).toEqual([
      { name: 'A', written: 'a' }, { name: 'b', written: '"b"' }])
    expect(read('with film as (select 1 from dual) select film.| from film')).toBeNull()
    expect(read('with a as (select 1 from dual) select x.| from a x')).toBeNull()
  })

  it('are its variables, parameters and cursors before the cursor', () => {
    expect(read(`${PROCEDURE}|`)?.variables).toEqual(['a', 'b', 'v', 'c', 'cur'])
    expect(read('declare v number; w |')?.variables).toEqual(['v', 'w'])
    expect(read('create trigger r for insert on film compound trigger v number; before statement is a number; begin a := 1; end before statement; after each row is b number; begin |')?.variables)
      .toEqual(['v', 'b'])
    expect(read('begin for i in 1..10 loop |')?.variables).toEqual(['i'])
    // As they are written; "v" is another one than v.
    expect(read('declare "My Var" number; v number; "v" number; V number; begin |')?.variables).toEqual(['"My Var"', 'V', '"v"'])
    // The brackets of a trigger's WHEN hold no parameters.
    expect(read(`${TRIGGER}|`)?.variables).toEqual([])
    expect(read('declare v number; begin null; end;\n/\nselect |')?.variables).toEqual([])
    expect(read('create package body a is procedure b (x number) is begin null; end; procedure c is begin |')?.variables).toEqual([])
  })
})

describe('a line of EXEC', () => {
  it('ends there, also behind the cursor', () => {
    expect(tables('exec p(|)\nselect * from film;')).toEqual([])
    expect(tables('select | from film\nexec p')).toEqual(['FILM'])
    expect(tables('update a set x = |\nwhere y = (select 1 from b)')).toEqual(['A', 'B'])
  })

  it('is not one of PL/SQL in a labelled block', () => {
    expect(read("<<l>>\nbegin\n  null;\n  execute immediate 'x'\n  into |")?.inBlock).toBe(true)
  })
})

describe('the name being typed', () => {
  it('is what a completion replaces, from its quote to its end', () => {
    expect(read('select fi| from film')).toMatchObject({ typed: 'fi', quote: null, typedLength: 2, restLength: 0 })
    expect(read('select "fi|lm" from film')).toMatchObject({ typed: 'fi', quote: '"', typedLength: 3, restLength: 3 })
    expect(read('select v$fi|')).toMatchObject({ typed: 'v$fi', typedLength: 4 })
  })

  it('has the names before its dots, as the server keeps them', () => {
    expect(read('select f.|')?.dotted).toEqual(['F'])
    expect(read('select sakila."a b".c|')?.dotted).toEqual(['SAKILA', 'a b'])
    expect(read('select a|')?.dotted).toBeNull()
  })
})

describe('the keywords', () => {
  it('have the case of the typed word', () => {
    expect(read('sel|')?.keywords).toContain('select')
    expect(read('SEL|')?.keywords).toContain('SELECT')
  })

  it.each<[string, string[]]>([
    ['select * from film f|', []],
    ['select * from film fi|', []],
    ['select * from store st|', []],
    ['select * from store sta|', ['start']],
    ['select * from country co|', []],
    ['select * from offers fo|', []],
    ['select * from film wh|', ['where']],
    ['create trigger r bef|', ['before']],
    ['create trigger r before insert on film for each row beg|', ['begin']],
    ['create trigger r before insert on film for each row dec|', ['declare']],
    ['select * from film f or|', ['order']],
    ['insert into film va|', ['values']],
    ['update film se|', ['select', 'set']],
    ['select a from film where a or|', ['order', 'or']],
    ['select sum(a) ov|', ['over']],
    ['declare be|', ['begin']],
    ['declare v_id|', []],
    ['begin x := c%not|', ['found', 'isopen', 'notfound', 'rowcount', 'rowtype', 'type']],
    // Aliases that begin like a word which can't follow a table that is read.
    ['select * from rental re|', []],
    ['select * from film va|', []],
    ['select * from sets se|', []],
    ['delete from film re|', ['returning']],
    ['insert into film va|', ['values']],
    ['select type fr|', ['from']],
    ['select * from film where type an|', ['and']],
  ])('fit what they follow: %s', (text, expected) => {
    expect(read(text)?.keywords).toEqual(expected)
  })

  it('are left out where a name must stand', () => {
    expect(['select * from |', 'select f.|', 'select "|', 'exec |', 'drop package |'].map(text => read(text)?.keywords)).toEqual([[], [], [], [], []])
  })
})

it('a typed space opens the list where a name fits', () => {
  expect(['select * from |', 'select |', 'update a set |', 'drop table |', 'exec |'].map(text => read(text)?.opensOnSpace)).toEqual([true, true, true, true, true])
  expect(['select a |', 'select * from a order |', 'select a, |', 'begin execute |'].map(text => read(text)?.opensOnSpace)).toEqual([false, false, false, false])
})

it('reads a script of a million characters in time', () => {
  for (const line of ['<<a>> p;\n', '<<a;\n', "insert into film (title) values ('it''s');\n", "begin\n  p(q'[it's]');\nend;\n/\n", 'select a\nfrom b\n']) {
    const script = line.repeat(Math.ceil(1_000_000 / line.length))
    const start = performance.now()
    readOracle(`${script};select  from film`, script.length + 8)
    expect(performance.now() - start).toBeLessThan(1000)
  }
})
