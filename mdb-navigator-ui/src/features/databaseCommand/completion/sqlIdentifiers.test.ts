import { describe, expect, it } from 'vitest'
import { quoteIdentifier, unquoteIdentifier } from './sqlIdentifiers'

describe('quoteIdentifier', () => {
  it('leaves a plain lower case name alone', () => {
    expect(quoteIdentifier('users')).toBe('users')
    expect(quoteIdentifier('_x1')).toBe('_x1')
    expect(quoteIdentifier('a$b')).toBe('a$b')
  })

  it('quotes a name with capitals or spaces', () => {
    expect(quoteIdentifier('Mixed Case')).toBe('"Mixed Case"')
    expect(quoteIdentifier('Users')).toBe('"Users"')
  })

  it('quotes a reserved word', () => {
    expect(quoteIdentifier('select')).toBe('"select"')
    expect(quoteIdentifier('user')).toBe('"user"')
  })

  it('doubles a quote inside the name', () => {
    expect(quoteIdentifier('a"b')).toBe('"a""b"')
    expect(quoteIdentifier('Smoke "Quoted"')).toBe('"Smoke ""Quoted"""')
  })

  it('quotes a name that starts with a digit', () => {
    expect(quoteIdentifier('1abc')).toBe('"1abc"')
  })
})

describe('unquoteIdentifier', () => {
  it('removes the quotes and keeps the case', () => {
    expect(unquoteIdentifier('"Mixed Case"')).toBe('Mixed Case')
  })

  it('turns a doubled quote inside into one quote', () => {
    expect(unquoteIdentifier('"a""b"')).toBe('a"b')
  })

  it('lower-cases an unquoted name, as PostgreSQL folds it', () => {
    expect(unquoteIdentifier('Actor')).toBe('actor')
  })

  it('round-trips with quoteIdentifier', () => {
    for (const name of ['users', 'Mixed Case', 'select', 'a"b', '_x1', '1abc', 'Smoke "Quoted"']) {
      expect(unquoteIdentifier(quoteIdentifier(name))).toBe(name)
    }
  })
})
