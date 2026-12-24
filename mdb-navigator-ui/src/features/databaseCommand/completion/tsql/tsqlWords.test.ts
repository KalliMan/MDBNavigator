import { describe, expect, it } from 'vitest'
import { quoteTsqlIdentifier, TSQL_KEYWORDS, TSQL_RESERVED_WORDS, TSQL_WORDS_AFTER_NAME } from './tsqlWords'

describe('quoteTsqlIdentifier', () => {
  it.each(['film', 'Customers', '_total', 'a1', 'a@b#c$d', 'Größe', 'Клиенти', 'name'])('leaves %s bare', name => {
    expect(quoteTsqlIdentifier(name)).toBe(name)
  })

  it.each([
    ['Order Items', '[Order Items]'],
    ['1st', '[1st]'],
    ['a-b', '[a-b]'],
    ['', '[]'],
    ['a]b', '[a]]b]'],
    ['a[b', '[a[b]'],
    ['say "hi"', '[say "hi"]'],
    ['$total', '[$total]'],
    // A temporary table or a variable is written as it is, but such a name in the catalog is an ordinary one.
    ['#x', '[#x]'],
    ['@x', '[@x]'],
  ])('quotes %s', (name, quoted) => {
    expect(quoteTsqlIdentifier(name)).toBe(quoted)
  })

  it.each(['order', 'Order', 'USER', 'key', 'Percent', 'go'])('quotes the reserved word %s in any case', name => {
    expect(quoteTsqlIdentifier(name)).toBe(`[${name}]`)
  })

  it('quotes letters that SQL Server may not take bare', () => {
    expect(quoteTsqlIdentifier('名前')).toBe('[名前]')
  })
})

describe('the word lists', () => {
  it('have no word twice and are in upper case', () => {
    for (const words of [TSQL_KEYWORDS, TSQL_WORDS_AFTER_NAME]) {
      expect(new Set(words).size).toBe(words.length)
      expect(words.filter(word => word !== word.toUpperCase())).toEqual([])
    }
  })

  it.each(['GO', 'TEXTSIZE', 'SEMANTICKEYPHRASETABLE', 'SEMANTICSIMILARITYTABLE', 'DUMP', 'LOAD', 'COMPUTE'])('reserve %s but do not offer it', word => {
    expect(TSQL_RESERVED_WORDS.has(word)).toBe(true)
    expect(TSQL_KEYWORDS).not.toContain(word)
    expect(TSQL_WORDS_AFTER_NAME).not.toContain(word)
  })

  // Without them, Enter after the whole word takes a longer one: TEXTSIZE, CURRENT_TIMESTAMP, STATISTICS.
  it.each(['TEXT', 'TIMESTAMP', 'STATIC'])('offer %s', word => {
    expect(TSQL_KEYWORDS).toContain(word)
  })
})
