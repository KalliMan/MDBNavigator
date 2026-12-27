import { describe, expect, it } from 'vitest'
// Monaco's own Monarch code, which has no typings. It works without a DOM.
// @ts-expect-error no typings
import * as monarchCompile from 'monaco-editor/esm/vs/editor/standalone/common/monarch/monarchCompile.js'
// @ts-expect-error no typings
import * as monarchLexer from 'monaco-editor/esm/vs/editor/standalone/common/monarch/monarchLexer.js'
import * as words from '../completion/mongodb/mongoWords'
import { mongoConfiguration, mongoLanguage } from './mongoLanguage'

interface Tokenizer {
  getInitialState(): unknown
  tokenize(line: string, hasEol: boolean, state: unknown): { tokens: { offset: number; type: string }[]; endState: unknown }
}

const { compile } = monarchCompile as { compile: (id: string, language: unknown) => unknown }
const { MonarchTokenizer } = monarchLexer as { MonarchTokenizer: new (...args: unknown[]) => Tokenizer }

const tokenizer = new MonarchTokenizer(
  { requestBasicLanguageFeatures: () => undefined, isRegisteredLanguageId: () => false, languageIdCodec: { encodeLanguageId: () => 1 } },
  { getColorTheme: () => ({ tokenTheme: {} }) },
  'mongodb',
  compile('mongodb', mongoLanguage),
  { getValue: () => 20000, onDidChangeConfiguration: () => ({ dispose: () => undefined }) },
)

// Every token but the blanks: "db:keyword".
function tokens(...lines: string[]): string[] {
  let state = tokenizer.getInitialState()
  return lines.flatMap(line => {
    const result = tokenizer.tokenize(line, true, state)
    state = result.endState
    return result.tokens
      .map((token, i) => ({ text: line.slice(token.offset, result.tokens[i + 1]?.offset), type: token.type.replace('.mongodb', '') }))
      .filter(token => token.type !== 'white')
      .map(token => `${token.text}:${token.type}`)
  })
}

// The kinds alone, without the marks between them.
const kinds = (line: string) => tokens(line).filter(token => !token.includes(':delimiter'))

describe("the colours of MongoDB's commands", () => {
  it('know a command', () => {
    expect(tokens('db.films.find({ year: { $gt: 2000 } }).limit(5);')).toEqual([
      'db:keyword', '.:delimiter', 'films:identifier', '.:delimiter', 'find:predefined', '(:delimiter.parenthesis', '{:delimiter.curly',
      'year:identifier', '::delimiter', '{:delimiter.curly', '$gt:operator', '::delimiter', '2000:number', '}:delimiter.curly', '}:delimiter.curly',
      '):delimiter.parenthesis', '.:delimiter', 'limit:predefined', '(:delimiter.parenthesis', '5:number', '):delimiter.parenthesis', ';:delimiter'])
  })

  it('know every word of the lists', () => {
    const {
      MONGO_DATABASE_METHODS, MONGO_COLLECTION_METHODS, MONGO_FIND_METHODS, MONGO_AGGREGATE_METHODS, MONGO_CONSTRUCTORS, MONGO_JSON_KEYS,
      // "updateOne.upsert": a name like any other, without a colour.
      MONGO_OPTIONS,
      ...operators
    } = words
    expect(MONGO_OPTIONS.every(option => option.includes('.'))).toBe(true)
    for (const method of [MONGO_DATABASE_METHODS, MONGO_COLLECTION_METHODS, MONGO_FIND_METHODS, MONGO_AGGREGATE_METHODS].flat()) {
      expect(tokens(`${method}(`)[0]).toBe(`${method}:predefined`)
    }
    for (const type of MONGO_CONSTRUCTORS) {
      expect(tokens(`${type}(`)[0]).toBe(`${type}:type`)
    }
    for (const key of MONGO_JSON_KEYS) {
      expect(tokens(`${key}:`)[0]).toBe(`${key}:type`)
    }
    for (const operator of Object.values(operators).flat()) {
      expect(tokens(`${operator}:`)[0]).toBe(`${operator}:operator`)
    }
  })

  it('show a typing mistake', () => {
    expect(tokens('db.films.fnd()')).toContain('fnd:identifier')
    expect(kinds('{ $gtt: 1 }')).toEqual(['$gtt:identifier', '1:number'])
    expect(kinds('{ "$gtt": 1 }')).toEqual(['"$gtt":string', '1:number'])
    expect(tokens('ObjectID("a")')[0]).toBe('ObjectID:identifier')
  })

  it('know a name only in its place', () => {
    expect(tokens('db.find.count()')).toEqual(expect.arrayContaining(['find:identifier', 'count:predefined']))
    expect(kinds('{ find: 1, Date: 2, null: 3, db: 4 }')).toEqual([
      'find:identifier', '1:number', 'Date:identifier', '2:number', 'null:identifier', '3:number', 'db:identifier', '4:number'])
    expect(kinds('[$gt, "$year"]')).toEqual(['$gt:identifier', '"$year":string'])
    expect(tokens('mydb.films')[0]).toBe('mydb:identifier')
    expect(tokens('dbs.films')[0]).toBe('dbs:identifier')
    expect(tokens('db.db.find()').slice(0, 2)).toEqual(['db:keyword', '.db:identifier'])
  })

  it('know db at the end of a line and before a bracket', () => {
    expect(tokens('db', '  .films', '  .find()')).toEqual(expect.arrayContaining(['db:keyword', 'films:identifier', 'find:predefined']))
    expect(tokens('db["my-films"].drop()')).toEqual(expect.arrayContaining(['db:keyword', '"my-films":string', 'drop:predefined']))
  })

  it('know the operators and the types in quotes, as results are copied', () => {
    expect(kinds(`{ "$gt" : 1, '$in': [], "$oid": "a" }`)).toEqual([
      '":string', '$gt:operator', '":string', '1:number', `':string`, '$in:operator', `':string`, '":string', '$oid:type', '":string', '"a":string'])
  })

  it('know the values', () => {
    expect(kinds('[true, false, null, Infinity, -NaN, new Date("a"), MinKey, undefined]').filter(token => token !== '-:')).toEqual([
      'true:keyword', 'false:keyword', 'null:keyword', 'Infinity:number', 'NaN:number', 'new:keyword', 'Date:type', '"a":string', 'MinKey:type', 'undefined:identifier'])
  })

  it.each(['0', '1.5', '.5', '1.', '1.5e-3', '2E10', '0xFF', '0b11', '0o17', '5n', '1_000'])('know the number %s', number => {
    expect(tokens(number)).toEqual([`${number}:number`])
  })

  it.each(['12ab', '1.2.3', '5$'])('take %s for no number', text => {
    expect(tokens(text)).toEqual([`${text}:identifier`])
  })

  it.each([
    [String.raw`"it's \" // /* " ,1`],
    [String.raw`'say "\'" ' ,1`],
    ['"" ,1'],
    [String.raw`"C:\\" ,1`],
  ])('end a text at its own quote: %s', line => {
    expect(tokens(line).slice(-2)).toEqual([',:delimiter', '1:number'])
  })

  it('end a text with its line, unless a backslash is the last character', () => {
    for (const line of ['"abc', '"', String.raw`"a\n`, "'a b"]) {
      expect(tokens(line, 'db.')).toContain('db:keyword')
    }
    expect(tokens('"abc\\', 'db.x" ,1')).toEqual(['"abc:string', '\\:string.escape', 'db.x":string', ',:delimiter', '1:number'])
  })

  it('know a regular expression', () => {
    for (const regex of ['/a/', '/^the .*$/i', String.raw`/a\/b/`, '/[/]/m', String.raw`/[\]/]x/`, "/it's/"]) {
      expect(tokens(`${regex} ,1`)).toEqual([`${regex}:regexp`, ',:delimiter', '1:number'])
    }
    // Not closed: to the end of the line, as the server reads it.
    expect(tokens('/abc })', '1')).toEqual(['/abc }):regexp', '1:number'])
  })

  it('know the comments', () => {
    expect(tokens('1 // db.x', '2')).toEqual(['1:number', '// db.x:comment', '2:number'])
    expect(tokens('/* db. *', 'db. **/ 1')).toEqual(['/* db. *:comment', 'db. **/:comment', '1:number'])
    expect(tokens('/**/ 1')).toEqual(['/**/:comment', '1:number'])
  })

  it('go on in a text in backticks over a line break', () => {
    expect(tokens('`a', 'db.` 1')).toEqual(['`a:string', 'db.`:string', '1:number'])
  })

  it('know names with other letters', () => {
    expect(tokens('größe_1: 1')[0]).toBe('größe_1:identifier')
  })

  it('stay quick on a long line of broken text', () => {
    const began = performance.now()
    for (const part of ['/[', '/a', '"', '$a', '(', '\\', '1.']) {
      tokens(part.repeat(5000))
    }
    expect(performance.now() - began).toBeLessThan(5000)
  })
})

describe('the words of the editor', () => {
  const wordsOf = (text: string) => text.match(new RegExp(mongoConfiguration.wordPattern!.source, 'g'))

  it('have the $ of an operator', () => {
    expect(wordsOf('db.films.find({ $gt: 1.5, "a-b": größe })')).toEqual(['db', 'films', 'find', '$gt', '1.5', 'a', 'b', 'größe'])
  })
})
