import { describe, expect, it } from 'vitest'
import { tokenize } from './tsqlTokens'

const kinds = (text: string) => tokenize(text).tokens.map(token => `${token.kind}:${token.text}`)

describe('tokenize', () => {
  it('reads words, names, numbers, strings and symbols', () => {
    expect(kinds("select [a b], \"c\"\"d\", 1.5, N'it''s' from dbo.film")).toEqual([
      'word:select', 'name:a b', 'symbol:,', 'name:c"d', 'symbol:,', 'number:1.5', 'symbol:,', 'string:',
      'word:from', 'word:dbo', 'symbol:.', 'word:film'])
  })

  it('gives a word in upper case too, and a quoted name never', () => {
    expect(tokenize('From [From]').tokens.map(token => token.word)).toEqual(['FROM', ''])
  })

  it('tells a quoted name that looks like a symbol from the symbol', () => {
    expect(tokenize('[(] (').tokens.map(token => token.symbol)).toEqual(['', '('])
  })

  it('undoubles ]] in a name', () => {
    expect(kinds('[a]]b]')).toEqual(['name:a]b'])
  })

  it('takes variables and temporary tables as words', () => {
    expect(kinds('@id @@rowcount #t ##t')).toEqual(['word:@id', 'word:@@rowcount', 'word:#t', 'word:##t'])
  })

  it('leaves comments out, nested ones too', () => {
    expect(kinds('a -- b\n/* c /* d */ e */ f')).toEqual(['word:a', 'word:f'])
  })

  it.each(["select 'a", "select 'a''", '-- a', 'a /* b', 'a /* b /* c */'])('says that %s ends inside a comment or a string', text => {
    expect(tokenize(text).endsInside).toBe(true)
  })

  it.each(["select 'a'", '-- a\n', 'a /* b */', '[a', 'a - b'])('says that %s does not', text => {
    expect(tokenize(text).endsInside).toBe(false)
  })

  it('ends a quoted name that is not closed at the end of its line', () => {
    const { tokens } = tokenize('select [Order\nfrom t')
    expect(tokens.map(token => [token.text, token.isOpen])).toEqual([['select', false], ['Order', true], ['from', false], ['t', false]])
  })

  it('sees GO only alone on its line', () => {
    expect(kinds('select 1\ngo\nselect 2\n  GO 5 -- twice\r\nGO')).toEqual([
      'word:select', 'number:1', 'go:go', 'word:select', 'number:2', 'go:GO', 'go:GO'])
    expect(kinds('select go\nfrom go t')).not.toContain('go:go')
  })

  it('starts at a position and counts places from the start of the text', () => {
    expect(tokenize('select a', 7).tokens).toMatchObject([{ text: 'a', start: 7, end: 8 }])
  })
})
