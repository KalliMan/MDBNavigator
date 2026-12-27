import { describe, expect, it } from 'vitest'
// Monaco's own Monarch code, which has no typings. It works without a DOM.
// @ts-expect-error no typings
import * as monarchCompile from 'monaco-editor/esm/vs/editor/standalone/common/monarch/monarchCompile.js'
// @ts-expect-error no typings
import * as monarchLexer from 'monaco-editor/esm/vs/editor/standalone/common/monarch/monarchLexer.js'
import { sqliteLanguage } from './sqliteLanguage'

interface Tokenizer {
  getInitialState(): unknown
  tokenize(line: string, hasEol: boolean, state: unknown): { tokens: { offset: number; type: string }[]; endState: unknown }
}

const { compile } = monarchCompile as { compile: (id: string, language: unknown) => unknown }
const { MonarchTokenizer } = monarchLexer as { MonarchTokenizer: new (...args: unknown[]) => Tokenizer }

const tokenizer = new MonarchTokenizer(
  { requestBasicLanguageFeatures: () => undefined, isRegisteredLanguageId: () => false, languageIdCodec: { encodeLanguageId: () => 1 } },
  { getColorTheme: () => ({ tokenTheme: {} }) },
  'sqlite',
  compile('sqlite', sqliteLanguage),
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

describe("SQLite's colours", () => {
  it('know its words', () => {
    expect(tokens('select a from t where b glob ? order by 1 limit 5')).toEqual([
      'select:keyword', 'a:identifier', 'from:keyword', 't:identifier', 'where:keyword', 'b:identifier', 'glob:keyword', '?:variable',
      'order:keyword', 'by:keyword', '1:number', 'limit:keyword', '5:number'])
    expect(tokens('PRAGMA table_info(t)')[0]).toBe('PRAGMA:keyword')
    expect(tokens('create table t(id integer primary key autoincrement) without rowid')).toEqual([
      'create:keyword', 'table:keyword', 't:identifier', '(:delimiter.paren', 'id:identifier', 'integer:type', 'primary:keyword', 'key:keyword',
      'autoincrement:keyword', '):delimiter.paren', 'without:keyword', 'rowid:identifier'])
  })

  it("know a trigger's body", () => {
    expect(tokens('create trigger r after insert on t begin', '  update t set a = new.a;', 'end; select 1').filter(token => token.endsWith(':keyword'))).toEqual(
      ['create', 'trigger', 'after', 'insert', 'on', 'begin', 'update', 'set', 'end', 'select'].map(word => `${word}:keyword`))
  })

  it.each([['"a""b" c'], ['`a``b` c'], ['[a"b] c'], ['"from" c']])('know a quoted name: %s', line => {
    const [name, ...rest] = tokens(line)
    expect(name).toBe(`${line.slice(0, -2)}:identifier.quote`)
    expect(rest).toEqual(['c:identifier'])
  })

  it('end a name in brackets at the first closing one', () => {
    expect(tokens('[a]] c')).toContain('c:identifier')
  })

  it.each([
    ["select 'it''s' from t"],
    [String.raw`select 'C:\' from t`],
    ["select x'00ff' from t"],
    ["select X'' from t"],
  ])('end a text at its own quote: %s', line => {
    expect(tokens(line)).toContain('from:keyword')
  })

  it('go on in a text and in a comment over a line break', () => {
    expect(tokens("select 'a -- b", "from' from t").filter(token => token === 'from:keyword')).toHaveLength(1)
    expect(tokens('/* select', 'select */ select 1')).toContain('select:keyword')
  })

  it('take x for a blob only right before a quote', () => {
    expect(tokens("x'00ff'")).toEqual(["x'00ff':string"])
    expect(tokens("max 'a'")[0]).toBe('max:identifier')
  })

  it('take two dashes for a comment anywhere', () => {
    expect(tokens('5--1')).toEqual(['5:number', '--1:comment'])
    expect(tokens('5 +-- c')).toEqual(['5:number', '+:operator.symbol', '-- c:comment'])
  })

  it.each(['0', '1_000', '0xFF_ff', '1.5e-3', '.5', '1.', '2E10'])('know the number %s', number => {
    expect(tokens(number)).toEqual([`${number}:number`])
  })

  it.each(['?', '?12', ':a', '@a', '$a'])('know the parameter %s', parameter => {
    expect(tokens(`${parameter} + 1`)[0]).toBe(`${parameter}:variable`)
  })

  it('know a function only in front of a bracket', () => {
    expect(tokens('count(*)')[0]).toBe('count:predefined')
    expect(tokens('replace (a, b, c)')[0]).toBe('replace:predefined')
    expect(tokens('select count from t')).toContain('count:identifier')
    expect(tokens('a in (1)')).toContain('in:keyword')
    expect(tokens('varchar(20)')[0]).toBe('varchar:type')
  })

  it('know names with other letters', () => {
    expect(tokens('größe')).toEqual(['größe:identifier'])
    expect(tokens('漢字_1$ = 1')[0]).toBe('漢字_1$:identifier')
  })
})
