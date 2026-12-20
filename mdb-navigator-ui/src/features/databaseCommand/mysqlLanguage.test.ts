import { describe, expect, it } from 'vitest'
// Monaco's own Monarch code, which has no typings. It works without a DOM.
// @ts-expect-error no typings
import * as monarchCompile from 'monaco-editor/esm/vs/editor/standalone/common/monarch/monarchCompile.js'
// @ts-expect-error no typings
import * as monarchLexer from 'monaco-editor/esm/vs/editor/standalone/common/monarch/monarchLexer.js'
import { mysqlLanguage } from './mysqlLanguage'

interface Tokenizer {
  getInitialState(): unknown
  tokenize(line: string, hasEol: boolean, state: unknown): { tokens: { offset: number; type: string }[]; endState: unknown }
}

const { compile } = monarchCompile as { compile: (id: string, language: unknown) => unknown }
const { MonarchTokenizer } = monarchLexer as { MonarchTokenizer: new (...args: unknown[]) => Tokenizer }

const tokenizer = new MonarchTokenizer(
  { requestBasicLanguageFeatures: () => undefined, isRegisteredLanguageId: () => false, languageIdCodec: { encodeLanguageId: () => 1 } },
  { getColorTheme: () => ({ tokenTheme: {} }) },
  'mysql',
  compile('mysql', mysqlLanguage),
  { getValue: () => 20000, onDidChangeConfiguration: () => ({ dispose: () => undefined }) },
)

// Every token but the blanks: "select:keyword".
function tokens(...lines: string[]): string[] {
  let state = tokenizer.getInitialState()
  return lines.flatMap(line => {
    const result = tokenizer.tokenize(line, true, state)
    state = result.endState
    return result.tokens
      .map((token, i) => ({ text: line.slice(token.offset, result.tokens[i + 1]?.offset), type: token.type.replace('.sql', '') }))
      .filter(token => token.type !== 'white')
      .map(token => `${token.text}:${token.type}`)
  })
}

describe("MySQL's colours", () => {
  it.each([
    [String.raw`select 'it\'s' from t`],
    [String.raw`select "a\"b", 1 from t`],
    [String.raw`select 'C:\\' from t`],
    ["select 'it''s' from t"],
  ])('end a text at its own quote: %s', line => {
    expect(tokens(line)).toContain('from:keyword')
  })

  it('go on in a text over a line that ends with a backslash', () => {
    expect(tokens("select 'a\\", "b' from t")).toContain('from:keyword')
  })

  it('take two dashes for a comment only before a blank', () => {
    expect(tokens('5--1')).toEqual(['5:number', '--:operator.symbol', '1:number'])
    expect(tokens('1 -- c')).toEqual(['1:number', '-- c:comment'])
    expect(tokens('# c')).toEqual(['# c:comment'])
  })

  it('show an executable comment as SQL', () => {
    expect(tokens('/*!40101 select 1 */ select 2')).toEqual(
      ['/*!40101:comment.quote', 'select:keyword', '1:number', '*/:comment.quote', 'select:keyword', '2:number'])
    expect(tokens('/* select 1 */ select 2').filter(token => token === 'select:keyword')).toHaveLength(1)
  })

  it('take a closing mark outside an executable comment for what it is', () => {
    expect(tokens('2*/*select*/3')).not.toContain('select:keyword')
    expect(tokens('/*!40101 select 1', ' */ select 2')).toEqual(['/*!40101:comment.quote', 'select:keyword', '1:number', '*/:comment.quote', 'select:keyword', '2:number'])
  })

  it('know DELIMITER at the start of a line', () => {
    expect(tokens('DELIMITER $$')).toEqual(['DELIMITER $$:keyword'])
    expect(tokens('select delimiter from t')).toContain('delimiter:identifier')
  })

  it('know a name in backticks', () => {
    expect(tokens('select `a``b` from t')).toContain('`a``b`:identifier.quote')
  })
})
