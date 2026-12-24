import { describe, expect, it } from 'vitest'
import {
  quoteSqliteIdentifier, SQLITE_FUNCTIONS, SQLITE_KEYWORDS, SQLITE_RESERVED_WORDS, SQLITE_TYPES, SQLITE_WORDS, SQLITE_WORDS_AFTER_BRACKET,
  SQLITE_WORDS_AFTER_TABLE, SQLITE_WORDS_AFTER_VALUE, SQLITE_WORDS_IN_EXPRESSION, SQLITE_WORDS_IN_WINDOW, sqliteNameKey,
} from './sqliteWords'

const AFTER_NAME = [SQLITE_WORDS_AFTER_TABLE.source, SQLITE_WORDS_AFTER_TABLE.INTO, SQLITE_WORDS_AFTER_TABLE.UPDATE,
  [...SQLITE_WORDS_AFTER_VALUE, ...SQLITE_WORDS_AFTER_BRACKET, ...SQLITE_WORDS_IN_WINDOW]]

describe('quoteSqliteIdentifier', () => {
  // key, first and left are keywords that SQLite also takes as names.
  it.each(['film', 'Customers', '_total', 'a1', 'a$b', 'Größe', 'Клиенти', '名前', 'key', 'First', 'left', 'date'])('leaves %s bare', name => {
    expect(quoteSqliteIdentifier(name)).toBe(name)
  })

  it.each([
    ['Order Items', '"Order Items"'],
    ['1st', '"1st"'],
    ['a-b', '"a-b"'],
    ['', '""'],
    ['say "hi"', '"say ""hi"""'],
    ['[a]', '"[a]"'],
    ['$total', '"$total"'],
    ['a€b', '"a€b"'],
    ['order', '"order"'],
    ['Group', '"Group"'],
    ['true', '"true"'],
  ])('quotes %s', (name, quoted) => {
    expect(quoteSqliteIdentifier(name)).toBe(quoted)
  })
})

it('names are the same in any case of A to Z only', () => {
  expect(sqliteNameKey('FILM')).toBe(sqliteNameKey('film'))
  expect(sqliteNameKey('É')).not.toBe(sqliteNameKey('é'))
})

describe('the word lists', () => {
  it('have no word twice and are in upper case', () => {
    for (const words of [SQLITE_KEYWORDS, SQLITE_TYPES, SQLITE_FUNCTIONS, [...SQLITE_RESERVED_WORDS], SQLITE_WORDS, SQLITE_WORDS_IN_EXPRESSION, ...AFTER_NAME]) {
      expect(new Set(words).size).toBe(words.length)
      expect(words.filter(word => word !== word.toUpperCase())).toEqual([])
    }
  })

  it('after a name and the reserved ones are keywords', () => {
    expect([...AFTER_NAME.flat(), ...SQLITE_RESERVED_WORDS].filter(word => !SQLITE_KEYWORDS.includes(word))).toEqual([])
  })

  it.each(['ATTACH', 'DETACH', 'VACUUM', 'VIRTUAL', 'REGEXP'])('do not offer %s', word => {
    expect(SQLITE_KEYWORDS).toContain(word)
    expect([...SQLITE_WORDS, ...SQLITE_WORDS_IN_EXPRESSION, ...AFTER_NAME.flat()]).not.toContain(word)
  })
})
