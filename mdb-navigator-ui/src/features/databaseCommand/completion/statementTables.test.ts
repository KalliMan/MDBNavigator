import { describe, expect, it } from 'vitest'
import { dottedPrefix, mergeTables, spaceOpensList, statementAround, tableFromText, tablesInStatement } from './statementTables'

describe('statementAround', () => {
  it('returns the statement the offset is in', () => {
    const text = 'select 1; select * from actor a; select 3'
    expect(statementAround(text, text.indexOf('actor') + 2).trim()).toBe('select * from actor a')
  })

  it('returns the whole text when there is no semicolon', () => {
    expect(statementAround('select 1', 3)).toBe('select 1')
  })

  it('works at the very start and the very end', () => {
    expect(statementAround('select 1; select 2', 0)).toBe('select 1')
    expect(statementAround('select 1; select 2', 18).trim()).toBe('select 2')
  })
})

describe('tablesInStatement', () => {
  it('finds a table with an alias, with and without AS', () => {
    expect(tablesInStatement('select * from actor a')).toEqual([{ schema: null, name: 'actor', alias: 'a' }])
    expect(tablesInStatement('select * from actor as a')).toEqual([{ schema: null, name: 'actor', alias: 'a' }])
  })

  it('reads a schema-qualified name', () => {
    expect(tablesInStatement('select * from public.actor x')).toEqual([{ schema: 'public', name: 'actor', alias: 'x' }])
  })

  it('unquotes names and keeps their case', () => {
    expect(tablesInStatement('select * from "Smoke ""Quoted"""."Mixed Case" m')).toEqual([
      { schema: 'Smoke "Quoted"', name: 'Mixed Case', alias: 'm' },
    ])
  })

  it('follows a comma-separated list', () => {
    expect(tablesInStatement('select * from actor a, film f where a.x = f.y')).toEqual([
      { schema: null, name: 'actor', alias: 'a' },
      { schema: null, name: 'film', alias: 'f' },
    ])
  })

  it('finds tables after join', () => {
    expect(tablesInStatement('select * from actor a join film_actor fa on fa.actor_id = a.actor_id left join film on true')).toEqual([
      { schema: null, name: 'actor', alias: 'a' },
      { schema: null, name: 'film_actor', alias: 'fa' },
      { schema: null, name: 'film', alias: null },
    ])
  })

  it('does not take the next clause word for an alias', () => {
    expect(tablesInStatement('select * from actor where actor_id = 1')).toEqual([{ schema: null, name: 'actor', alias: null }])
    expect(tablesInStatement('select * from actor order by 1')).toEqual([{ schema: null, name: 'actor', alias: null }])
  })

  it('finds the table of update and insert', () => {
    expect(tablesInStatement('update actor set x = 1')).toEqual([{ schema: null, name: 'actor', alias: null }])
    expect(tablesInStatement('insert into actor values (1)')).toEqual([{ schema: null, name: 'actor', alias: null }])
  })

  it('finds nothing in text without a table', () => {
    expect(tablesInStatement('select 1')).toEqual([])
    expect(tablesInStatement('select * from ')).toEqual([])
  })
})

describe('dottedPrefix', () => {
  it('reads a single part', () => {
    expect(dottedPrefix('select a.')).toEqual(['a'])
  })

  it('reads two parts', () => {
    expect(dottedPrefix('select * from public.actor.')).toEqual(['public', 'actor'])
  })

  it('leaves out the partial word after the last dot', () => {
    expect(dottedPrefix('select "My Schema".ta')).toEqual(['My Schema'])
    expect(dottedPrefix('select a.act')).toEqual(['a'])
  })

  it('reads a quoted part that contains a dot', () => {
    expect(dottedPrefix('select "a.b".')).toEqual(['a.b'])
  })

  it('reads the parts when the partial word after the dot starts with a quote', () => {
    expect(dottedPrefix('select * from "Smoke ""Quoted"""."Mi')).toEqual(['Smoke "Quoted"'])
    expect(dottedPrefix('select * from public."Mixed C')).toEqual(['public'])
    expect(dottedPrefix('select * from a."')).toEqual(['a'])
  })

  it('is null without a dot', () => {
    expect(dottedPrefix('select act')).toBeNull()
    expect(dottedPrefix('')).toBeNull()
  })

  it('is null for a number with a decimal point', () => {
    expect(dottedPrefix('select 1.')).toBeNull()
  })
})

describe('tableFromText', () => {
  it('reads a name, a schema-qualified name and a quoted one', () => {
    expect(tableFromText('actor', 'a')).toEqual({ schema: null, name: 'actor', alias: 'a' })
    expect(tableFromText('public.actor', null)).toEqual({ schema: 'public', name: 'actor', alias: null })
    expect(tableFromText('"Smoke ""Quoted"""."Mixed Case"', '"M"')).toEqual({ schema: 'Smoke "Quoted"', name: 'Mixed Case', alias: 'M' })
  })

  it('keeps the last two parts of a longer name', () => {
    expect(tableFromText('db.public.actor', null)).toEqual({ schema: 'public', name: 'actor', alias: null })
  })

  it('is null for text without a name', () => {
    expect(tableFromText('', null)).toBeNull()
  })
})

describe('mergeTables', () => {
  it('keeps the parser tables first and adds only the new ones', () => {
    const parsed = [{ schema: null, name: 'actor', alias: 'a' }]
    const found = [{ schema: null, name: 'actor', alias: 'a' }, { schema: null, name: 'film', alias: null }]
    expect(mergeTables(parsed, found)).toEqual([parsed[0], found[1]])
  })
})

describe('spaceOpensList', () => {
  it('is true directly after a word that introduces a name, in any case', () => {
    for (const word of ['from', 'JOIN', 'into', 'Update', 'table', 'select', 'where', 'and', 'or', 'on', 'by', 'set', 'having', 'returning']) {
      expect(spaceOpensList(`select x ${word} `)).toBe(true)
    }
    expect(spaceOpensList('from ')).toBe(true)
    expect(spaceOpensList('select * from t where a = 1 and  ')).toBe(true)
  })

  it('is false after a name or an alias', () => {
    expect(spaceOpensList('select * from actor ')).toBe(false)
    expect(spaceOpensList('select * from actor a ')).toBe(false)
    expect(spaceOpensList('select * from public.from ')).toBe(false)
  })

  it('is false after a comma, a bracket or an operator', () => {
    expect(spaceOpensList('select a, ')).toBe(false)
    expect(spaceOpensList('select (')).toBe(false)
    expect(spaceOpensList('select a = ')).toBe(false)
    expect(spaceOpensList('select count(a) ')).toBe(false)
  })

  it('is false at the start of a line, with no space, or after a quoted name', () => {
    expect(spaceOpensList('')).toBe(false)
    expect(spaceOpensList('   ')).toBe(false)
    expect(spaceOpensList('select * from')).toBe(false)
    expect(spaceOpensList('select * from "from" ')).toBe(false)
  })
})
