import { describe, expect, it } from 'vitest'
// Monaco's own Monarch code, which has no typings. It works without a DOM.
// @ts-expect-error no typings
import * as monarchCompile from 'monaco-editor/esm/vs/editor/standalone/common/monarch/monarchCompile.js'
// @ts-expect-error no typings
import * as monarchLexer from 'monaco-editor/esm/vs/editor/standalone/common/monarch/monarchLexer.js'
import { oracleConfiguration, oracleLanguage } from './oracleLanguage'

interface Tokenizer {
  getInitialState(): unknown
  tokenize(line: string, hasEol: boolean, state: unknown): { tokens: { offset: number; type: string }[]; endState: unknown }
}

const { compile } = monarchCompile as { compile: (id: string, language: unknown) => unknown }
const { MonarchTokenizer } = monarchLexer as { MonarchTokenizer: new (...args: unknown[]) => Tokenizer }

const tokenizer = new MonarchTokenizer(
  { requestBasicLanguageFeatures: () => undefined, isRegisteredLanguageId: () => false, languageIdCodec: { encodeLanguageId: () => 1 } },
  { getColorTheme: () => ({ tokenTheme: {} }) },
  'oracle',
  compile('oracle', oracleLanguage),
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
      .filter(token => token.type !== 'white' && token.text !== '')
      .map(token => `${token.text}:${token.type}`)
  })
}

const keywords = (...lines: string[]) => tokens(...lines).filter(token => token.endsWith(':keyword')).map(token => token.slice(0, -':keyword'.length))

describe("Oracle's colours", () => {
  it('know its words', () => {
    expect(tokens('select a, sysdate from t where rownum <= 5 minus select 1 from dual;')).toEqual([
      'select:keyword', 'a:identifier', ',:delimiter', 'sysdate:keyword', 'from:keyword', 't:identifier', 'where:keyword', 'rownum:keyword',
      '<=:operator.symbol', '5:number', 'minus:keyword', 'select:keyword', '1:number', 'from:keyword', 'dual:identifier', ';:delimiter'])
    expect(tokens('CREATE TABLE t (id NUMBER(10), v VARCHAR2(20 CHAR))').filter(token => token.endsWith(':type'))).toEqual(
      ['NUMBER:type', 'VARCHAR2:type', 'CHAR:type'])
  })

  it('know a block', () => {
    expect(keywords('declare', '  c t.id%type;', 'begin', '  for i in 1..10 loop', '    if sql%rowcount = 0 then raise; elsif i > 2 then exit; end if;',
      '  end loop;', 'exception when others then null;', 'end;', '/')).toEqual(
      ['declare', '%type', 'begin', 'for', 'in', 'loop', 'if', '%rowcount', 'then', 'raise', 'elsif', 'then', 'exit', 'end', 'if', 'end', 'loop',
        'exception', 'when', 'others', 'then', 'null', 'end'])
  })

  it('take 1..10 for a range', () => {
    expect(tokens('in 1..10')).toEqual(['in:keyword', '1:number', '..:delimiter', '10:number'])
    expect(tokens('in 1..least(a, 2)')).toContain('least:predefined')
  })

  it.each([
    ["select 'it''s' from t"], [String.raw`select 'C:\' from t`], ["select N'x' from t"],
    ["select q'[it's]' from t"], ["select Q'(it's)' from t"], ["select nq'{it's}' from t"], ["select q'<it's>' from t"],
    ["select q'!it's!' from t"], ["select q'|a|b|' from t"], ["select q'.a'b.' from t"], ["select q'XaxbX' from t"], ["select q'[]' from t"],
    ["select q'[a']' from t"], ["select q'[a'']' from t"], ["select q'\"a'\"' from t"], ["select q'_a'_' from t"], ["select q'&a'&' from t"], ["select q'$a'$' from t"],
  ])('end a text at its own end: %s', line => {
    const found = tokens(line)
    expect(found[0]).toBe('select:keyword')
    expect(found.slice(-2)).toEqual(['from:keyword', 't:identifier'])
    expect(found.slice(1, -2).every(token => /:string(\.escape)?$/.test(token))).toBe(true)
  })

  it('go on in a text, a comment and a hint over a line break', () => {
    expect(keywords("select 'a -- b", "from; ' from t")).toEqual(['select', 'from'])
    expect(keywords("select q'[a", "it's from", "]' from t")).toEqual(['select', 'from'])
    expect(keywords('/* select', 'select */ select 1')).toEqual(['select'])
    expect(tokens('select /*+ full(t)', 'parallel */ a')).toEqual(['select:keyword', '/*+ full(t):predefined', 'parallel */:predefined', 'a:identifier'])
  })

  it('show a hint as no comment', () => {
    expect(tokens('select --+ full(t)')).toEqual(['select:keyword', '--+ full(t):predefined'])
    expect(tokens('5--1')).toEqual(['5:number', '--1:comment'])
    expect(tokens('/**/ select')).toEqual(['/**/:comment.quote', 'select:keyword'])
  })

  it.each(['0', '1.5e-3', '.5', '1.', '2E10', '1.5f', '3d'])('know the number %s', number => {
    expect(tokens(number)).toEqual([`${number}:number`])
  })

  it.each([':new', ':1', ':OLD', ':größe'])('know the variable %s', name => {
    expect(tokens(`${name}.a`)).toEqual([`${name}:variable`, '.:delimiter', 'a:identifier'])
  })

  it('know an assignment', () => {
    expect(tokens('a:=b')).toEqual(['a:identifier', ':=:operator.symbol', 'b:identifier'])
  })

  it('take what stands behind a dot for a name', () => {
    expect(tokens('t.comment')).toEqual(['t:identifier', '.:delimiter', 'comment:identifier'])
    expect(tokens('x.count(1)')).toContain('count:identifier')
  })

  it('know a function only in front of a bracket', () => {
    expect(tokens('count(*)')[0]).toBe('count:predefined')
    expect(tokens('replace (a, b)')[0]).toBe('replace:predefined')
    expect(tokens('create or replace view v')).toContain('replace:keyword')
    expect(tokens('select rank from t')).toContain('rank:identifier')
    expect(tokens('a in (1)')).toContain('in:keyword')
  })

  it('know names', () => {
    expect(tokens('v$session s, serial#, größe, "from" "x"')).toEqual([
      'v$session:identifier', 's:identifier', ',:delimiter', 'serial#:identifier', ',:delimiter', 'größe:identifier', ',:delimiter',
      '"from":identifier.quote', '"x":identifier.quote'])
  })

  it("know SQL*Plus' lines where a statement begins", () => {
    expect(tokens("REM it's a remark", '  remark', "PROMPT it's -- text", 'prompt', 'exec p(1)')).toEqual([
      "REM it's a remark:comment", '  remark:comment', 'PROMPT:keyword', " it's -- text:string", 'prompt:keyword', 'exec:keyword', 'p:identifier',
      '(:delimiter.paren', '1:number', '):delimiter.paren'])
    expect(tokens('select a,', 'prompt', 'from t;', 'prompt x')).toEqual([
      'select:keyword', 'a:identifier', ',:delimiter', 'prompt:identifier', 'from:keyword', 't:identifier', ';:delimiter', 'prompt:keyword', ' x:string'])
    expect(tokens('begin', 'x;', 'rem := 1;')).toContain('rem:identifier')
  })

  it.each([['set serveroutput on'], ['SET DEFINE OFF'], ['exec p(1)'], ['execute p(1);'], ['show errors'], ['sho err'], ["set sqlprompt it's"], ["exec p('a''"]])('end with its line: %s', line => {
    const found = tokens(line, "prompt it's", "rem it's", 'select 1')
    expect(found[0]).toMatch(/:keyword$/)
    expect(found.slice(-5)).toEqual(['prompt:keyword', " it's:string", "rem it's:comment", 'select:keyword', '1:number'])
  })

  it("take the server's own SET for a statement", () => {
    expect(tokens('set role', 'rem', 'x').slice(-2)).toEqual(['rem:identifier', 'x:identifier'])
    expect(tokens('set transaction', 'prompt')).toContain('prompt:identifier')
  })

  it('end a block at an indented slash', () => {
    expect(tokens('begin p; end;', '  /  ', "rem it's").slice(-2)).toEqual(['  /  :delimiter', "rem it's:comment"])
  })

  it('end a statement at a line with a slash', () => {
    expect(tokens('select 1 from t', ' / ', 'rem x')).toEqual(['select:keyword', '1:number', 'from:keyword', 't:identifier', ' / :delimiter', 'rem x:comment'])
    expect(tokens('4 / 2')).toContain('/:operator.symbol')
  })

  it('take a whole name for a word', () => {
    expect('a.serial#, 1.5'.match(new RegExp(oracleConfiguration.wordPattern!.source, 'gi'))).toEqual(['a', 'serial#', '1.5'])
  })
})
