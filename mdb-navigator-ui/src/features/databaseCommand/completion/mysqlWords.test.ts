import { describe, expect, it } from 'vitest'
import { MYSQL_RESERVED_WORDS, quoteMySqlIdentifier, quoteMySqlRoutineName, unquoteMySqlIdentifier } from './mysqlWords'

describe('quoteMySqlIdentifier', () => {
  it('leaves a plain name bare, in its own case', () => {
    for (const name of ['film', 'Film', 'FILM_ACTOR', '_id', 'a$b', 'film2', '日本', 'café', 'Ünïcödé', 'x', 'textual']) {
      expect(quoteMySqlIdentifier(name), name).toBe(name)
    }
  })

  it('quotes a reserved word of either server, in any case', () => {
    // MySQL's, MariaDB's only (offset, returning), MySQL's only (rank, window), MySQL 9's (library), and a SELECT's options.
    // And value (MariaDB's INSERT INTO value) and quick (MySQL's DELETE quick FROM quick JOIN ...).
    for (const name of ['order', 'Select', 'KEY', 'offset', 'returning', 'rank', 'window', 'library', 'sql_no_cache', 'sql_buffer_result',
      'value', 'Quick']) {
      expect(quoteMySqlIdentifier(name), name).toBe('`' + name + '`')
    }
  })

  it('leaves the keywords that aren\'t reserved bare', () => {
    for (const name of ['text', 'date', 'status', 'name', 'comment', 'year', 'user', 'action', 'type', 'data']) {
      expect(MYSQL_RESERVED_WORDS.has(name), name).toBe(false)
      expect(quoteMySqlIdentifier(name), name).toBe(name)
    }
  })

  it('quotes what a reader could take for something else, and doubles a backtick', () => {
    for (const [name, quoted] of [
      ['My Table', '`My Table`'], ['a`b', '`a``b`'], ['1film', '`1film`'], ['1e5', '`1e5`'], ['$x', '`$x`'], ['a-b', '`a-b`'],
      ['a.b', '`a.b`'], ['a\u00a0b', '`a\u00a0b`'], ['a\u3000b', '`a\u3000b`'], ['_latin1', '`_latin1`'], ['_UTF8MB4', '`_UTF8MB4`'],
      ['_binary', '`_binary`'], ['', '``'], ['"x"', '`"x"`'],
    ]) {
      expect(quoteMySqlIdentifier(name), name).toBe(quoted)
    }
  })
})

describe('quoteMySqlRoutineName', () => {
  it('quotes a routine named like a keyword of either server, which a call needs', () => {
    // MySQL's (status, name), MariaDB's only (lastval), both (code), and a reserved word.
    for (const name of ['code', 'Status', 'name', 'lastval', 'order']) {
      expect(quoteMySqlRoutineName(name), name).toBe('`' + name + '`')
    }
    expect(quoteMySqlRoutineName('inventory_in_stock')).toBe('inventory_in_stock')
    expect(quoteMySqlRoutineName('My F')).toBe('`My F`')
  })
})

describe('unquoteMySqlIdentifier', () => {
  it('takes the backticks off and keeps the case', () => {
    expect(unquoteMySqlIdentifier('`My ``x```')).toBe('My `x`')
    expect(unquoteMySqlIdentifier('Film')).toBe('Film')
    expect(unquoteMySqlIdentifier(' film ')).toBe('film')
  })
})
