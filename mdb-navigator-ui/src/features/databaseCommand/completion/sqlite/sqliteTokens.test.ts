import { describe, expect, it } from 'vitest'
import { tokenize } from './sqliteTokens'

const kinds = (text: string) => tokenize(text).tokens.map(token => `${token.kind}:${token.text}`)

// The rest is as in tsqlTokens.test.ts; here is what SQLite does its own way.
describe('tokenize', () => {
  it('reads words, names, numbers, strings, parameters and symbols', () => {
    expect(kinds(`select [a b], "c""d", \`e\`\`f\`, 1.5e3, .5, 'it''s', x'00', :a, @b, $c, ?1 from main.film`)).toEqual([
      'word:select', 'name:a b', 'symbol:,', 'name:c"d', 'symbol:,', 'name:e`f', 'symbol:,', 'number:1.5e3', 'symbol:,', 'number:.5', 'symbol:,',
      'string:', 'symbol:,', 'string:', 'symbol:,', 'parameter::a', 'symbol:,', 'parameter:@b', 'symbol:,', 'parameter:$c', 'symbol:,',
      'parameter:?1', 'word:from', 'word:main', 'symbol:.', 'word:film'])
  })

  it('ends a name in brackets at the first closing one', () => {
    expect(kinds('[a]]')).toEqual(['name:a', 'symbol:]'])
  })

  it('takes every character beyond ASCII as a letter', () => {
    expect(kinds('größe 名前 a€b')).toEqual(['word:größe', 'word:名前', 'word:a€b'])
  })

  it('leaves comments out, which do not nest', () => {
    expect(kinds('a -- b\n/* c /* d */ e')).toEqual(['word:a', 'word:e'])
  })

  it.each(["select 'a", "select 'a''", "x'0", '-- a', 'a /* b'])('says that %s ends inside a comment or a string', text => {
    expect(tokenize(text).endsInside).toBe(true)
  })

  it.each(["select 'a'", '-- a\n', 'a /* b */', '"a', 'a - b', '5--1\n'])('says that %s does not', text => {
    expect(tokenize(text).endsInside).toBe(false)
  })

  it('ends an open name with its line', () => {
    expect(tokenize('"a b\nc').tokens.map(({ text, isOpen }) => [text, isOpen])).toEqual([['a b', true], ['c', false]])
  })
})
