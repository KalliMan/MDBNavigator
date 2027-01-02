import { describe, expect, it } from 'vitest'
import { tokenize } from './oracleTokens'

const kinds = (text: string) => tokenize(text).tokens.map(token => `${token.kind}:${token.text}`)

describe('tokenize', () => {
  it('reads words, names, numbers, parameters, strings and symbols', () => {
    expect(kinds(`select "a B", v$x#1, 1.5e3, N'it''s', :id from größe`)).toEqual([
      'word:select', 'name:a B', 'symbol:,', 'word:v$x#1', 'symbol:,', 'number:1.5e3', 'symbol:,', 'string:', 'symbol:,', 'parameter::id', 'word:from', 'word:größe'])
  })

  it('takes := for no parameter and 1..10 for two numbers', () => {
    expect(kinds('a:=1..10')).toEqual(['word:a', 'symbol::', 'symbol:=', 'number:1', 'symbol:.', 'number:.10'])
  })

  it.each(["q'[it's]'", "q'(a'b)'", "Q'{a'}'", "nq'<'>'", "q'!it's!'"])('reads %s as one string', text => {
    expect(kinds(`${text} x`)).toEqual(['string:', 'word:x'])
  })

  it.each(["select 'a", "select q'[a'", "select q'[a]", "select q'", '-- a', 'a /* b'])('says that %s ends inside a comment or a string', text => {
    expect(tokenize(text).endsInside).toBe(true)
  })

  it.each(["select 'a'", "select q'[a]'", '-- a\n', 'a /* /* b */', '"a', 'a - b'])('says that %s does not', text => {
    expect(tokenize(text).endsInside).toBe(false)
  })

  it('sees an end in a line with only a slash, not in a division', () => {
    expect(kinds('a\n / \nb')).toEqual(['word:a', 'end:/', 'word:b'])
    expect(kinds('a / b')).toEqual(['word:a', 'symbol:/', 'word:b'])
  })

  it("ends SQL*Plus' own lines with the line", () => {
    expect(kinds('set serveroutput on\nselect')).toEqual(['word:set', 'word:serveroutput', 'word:on', 'end:', 'word:select'])
    expect(kinds('exec a\nselect')).toEqual(['word:exec', 'word:a', 'end:', 'word:select'])
    expect(kinds('exec a\n')).toEqual(['word:exec', 'word:a', 'end:'])
    expect(kinds('exec a;\nselect')).toEqual(['word:exec', 'word:a', 'symbol:;', 'word:select'])
    expect(kinds("prompt it's\nrem it's\nselect")).toEqual(['word:select'])
    expect(kinds('set transaction\nread only')).toEqual(['word:set', 'word:transaction', 'word:read', 'word:only'])
  })

  it('knows them only where a statement begins', () => {
    expect(kinds('update t\nset a = 1\n, b')).not.toContain('end:')
    expect(kinds("begin\n  rem := 1;\n  execute immediate 'x'\n  using a; end;")).not.toContain('end:')
    expect(kinds('create or replace procedure p is begin a;\nexecute immediate b\nusing c; end;')).not.toContain('end:')
    expect(tokenize('set a = 1\nwhere', 0, false).tokens.map(token => token.kind)).not.toContain('end')
    expect(kinds('begin a; end;\n/\nset echo on\nselect')).toContain('end:')
  })

  it('counts places from the start of the text', () => {
    expect(tokenize('select a', 7).tokens).toMatchObject([{ text: 'a', start: 7, end: 8 }])
  })
})
