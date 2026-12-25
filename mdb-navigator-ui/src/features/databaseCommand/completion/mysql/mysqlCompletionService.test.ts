import type { languages } from 'monaco-editor/esm/vs/editor/edcore.main'
import { beforeAll, describe, expect, it, vi } from 'vitest'
// Comes with monaco-sql-languages: the parser its mysql worker runs.
import { MySQL } from 'dt-sql-parser/dist/parser/mysql'
import type { CompletionSchema } from '../../../../models/schema/completion/completionSchema'
import { mysqlCompletionService } from './mysqlCompletionService'
import { openBacktickRange, parserText } from './mysqlText'
import { loadEditorOrder, type EditorOrder } from '../editorOrder.testing'

const state = vi.hoisted(() => {
  const table = (name: string, ...columns: string[]) =>
    ({ schema: 'sakila', name, kind: 'table' as const, columns: columns.map(column => ({ name: column, dataType: 'int' })) })
  const schema: CompletionSchema = {
    connectionId: 'c1',
    databaseName: 'sakila',
    caseSensitive: true,
    searchPath: ['sakila'],
    schemas: ['sakila'],
    relations: [
      table('actor', 'actor_id', 'first_name'), table('film', 'film_id', 'title', 'length'), table('Film', 'Other'),
      table('film_text', 'film_id', 'description'), table('My Table', 'Order Id', 'a`b'), table('order', 'id'), table('日本', '名前'),
      { schema: 'sakila', name: 'film_list', kind: 'view', columns: [{ name: 'FID', dataType: 'int' }] },
    ],
    functions: [
      { schema: 'sakila', name: 'inventory_in_stock', kind: 'function' }, { schema: 'sakila', name: 'film_in_stock', kind: 'procedure' },
      { schema: 'sakila', name: 'code', kind: 'function' },
    ],
    truncated: false,
  }
  return { schema }
})
vi.mock('monaco-editor/esm/vs/editor/edcore.main', () => ({
  languages: { CompletionItemKind: { Field: 'column', Class: 'table', Interface: 'view', Module: 'schema', Function: 'function', Variable: 'variable', Keyword: 'keyword' } },
}))
vi.mock('../completionSchemaCache', () => ({ getCompletionSchema: () => Promise.resolve(state.schema) }))
vi.mock('../editorTargets', () => ({ editorTargetOf: () => ({ connectionId: 'c1', databaseName: 'sakila' }) }))

let editorOrder: EditorOrder
beforeAll(async () => { editorOrder = await loadEditorOrder() }, 60_000)

const parser = new MySQL()

// What the editor lists where | stands (at the end when there is none), the first being what Enter takes. Asked as the library
// does: its worker gets parserText's text, the service the editor's.
// space or backtick: the character that opened the list, as when it is typed; neither for Ctrl+Space and letters.
async function list(source: string, { space = false, backtick = false } = {}): Promise<string[]> {
  const at = source.includes('|') ? source.indexOf('|') : source.length
  const text = source.replace('|', '')
  const lines = text.slice(0, at).split('\n')
  const position = { lineNumber: lines.length, column: lines[lines.length - 1].length + 1 }
  const parsed = parserText(text)
  const suggestions = parser.getSuggestionAtCaretPosition(parsed, position)
  const entities = suggestions?.syntax.length ? parser.getAllEntities(parsed, position) : null
  const lineText = text.split('\n')[position.lineNumber - 1]
  const model = { getLineContent: () => lineText, getValue: () => text, getOffsetAt: () => at, uri: 'tab' }
  const context = { triggerKind: 0, triggerCharacter: space ? ' ' : backtick ? '`' : undefined } as languages.CompletionContext
  const items = await mysqlCompletionService(model as never, position as never, context as never, suggestions, entities, [])
  // What the items replace: from an open backtick on, or the word before the cursor.
  const before = lines[lines.length - 1]
  const quote = openBacktickRange(lineText, position.column)
  const typed = quote ? before.slice(quote.startColumn - 1) : /[\w$\u0080-\uFFFF]*$/.exec(before)?.[0] ?? ''
  return editorOrder(items as never, typed).map(item => item.insertText)
}

describe('mysqlCompletionService', () => {
  it('offers tables and views where one is named, quoted where MySQL needs it', async () => {
    for (const text of ['select * from ', 'select * from film f join ', 'update ', 'delete from ', 'insert into ', 'truncate table ',
      'drop table ', 'drop view ', 'table ']) {
      const items = await list(text)
      expect(items, text).toEqual(expect.arrayContaining(['actor', 'film', 'Film', '`My Table`', '`order`', '日本', 'film_list']))
      expect(items, text).not.toContain('title')
    }
    expect((await list('select * from fil'))[0]).toBe('film')
    expect((await list('select * from Fil'))[0]).toBe('Film')
    expect((await list('select * from ord'))[0]).toBe('`order`')
  })

  it('offers the columns of the statement\'s tables wherever an expression fits', async () => {
    for (const [text, first] of [
      ['select ti| from film', 'title'],
      ['select * from film where ti', 'title'],
      ['select * from film f join actor a on a.actor_id = f.film_id where first', 'first_name'],
      ['delete from film where le', 'length'],
      ['update film set ti', 'title'],
      ['update film set title = 1 where le', 'length'],
      ['select * from film group by le', 'length'],
      ['select * from film order by le', 'length'],
      ['select * from `My Table` where Ord', '`Order Id`'],
      ['select * from 日本 where 名', '名前'],
      ['select * from film_list where FI', 'FID'],
    ]) {
      expect((await list(text))[0], text).toBe(first)
    }
  })

  it('gives a column two tables have its table', async () => {
    expect((await list('select * from film f join film_text t on f.film_id = t.film_id where film_i'))[0]).toBe('f.film_id')
    expect((await list('select * from film join film_text using (film_id) where film_i'))[0]).toBe('film.film_id')
  })

  it('uses the aliases of a multi-table UPDATE and DELETE, where the parser reports the tables without them', async () => {
    // The server refuses film.title for a table that has an alias (1054).
    expect(await list('update film f join actor a on 1 set f.')).toEqual(['film_id', 'length', 'title'])
    expect((await list('update film f join film_text t on f.film_id = t.film_id set film_i'))[0]).toBe('f.film_id')
    expect((await list('delete f from film f join film_text t on f.film_id = t.film_id where film_i'))[0]).toBe('f.film_id')
    expect(await list('delete from film f where f.')).toEqual(['film_id', 'length', 'title'])
    // The same table twice, with two aliases.
    expect(await list('update film f join film g on 1 set g.')).toEqual(['film_id', 'length', 'title'])
  })

  it('offers a column bare where only a column\'s own name fits', async () => {
    // JOIN ... USING (film_id): a qualified name there is an error.
    expect((await list('select * from film f join film_text t using (film_i'))[0]).toBe('film_id')
    expect(await list('select * from film f join film_text t using (film_i')).not.toContain('f.film_id')
    expect((await list('select * from film f join film_text t using (title, film_i'))[0]).toBe('film_id')
  })

  it('counts a table in a derived table once', async () => {
    // The parser reads "(select … from film) d" as film d; the text's own reading finds film too.
    const items = await list('select * from (select film_id from film) d where ')
    expect(items.slice(0, 3)).toEqual(['film_id', 'length', 'title'])
    expect(items.filter(item => item.endsWith('film_id'))).toEqual(['film_id'])
  })

  it('offers what belongs to the name before the dot', async () => {
    expect(await list('select f.| from film f')).toEqual(['film_id', 'length', 'title'])
    expect(await list('select `f`.| from film as `f`')).toEqual(['film_id', 'length', 'title'])
    expect(await list('select film.| from film')).toEqual(['film_id', 'length', 'title'])
    expect(await list('select * from film f where f.')).toEqual(['film_id', 'length', 'title'])
    expect(await list('select * from `My Table` m where m.')).toEqual(['`a``b`', '`Order Id`'])
    expect(await list('select `My Table`.| from `My Table`')).toEqual(['`a``b`', '`Order Id`'])
    expect(await list('select sakila.film.| from sakila.film')).toEqual(['film_id', 'length', 'title'])
    expect(await list('select * from sakila.')).toEqual(expect.arrayContaining(['actor', 'film', '`My Table`', 'film_list']))
    expect(await list('select * from `sakila`.fi')).toEqual(expect.arrayContaining(['film', 'film_list']))
    // Only the open database's names are known.
    expect(await list('select * from other.')).toEqual([])
    expect(await list('select F.| from film f')).toEqual([])
  })

  it('completes a name in backticks, whether the editor closed it or not', async () => {
    expect((await list('select * from `fi|`'))[0]).toBe('film')
    expect((await list('select * from `My'))[0]).toBe('`My Table`')
    expect((await list('select * from `My|` where 1'))[0]).toBe('`My Table`')
    expect((await list('select * from film where `ti'))[0]).toBe('title')
    expect((await list('select * from `My Table` where `Ord'))[0]).toBe('`Order Id`')
    expect(await list('select * from `fi')).not.toContain('FROM')
  })

  it('stays closed for a typed backtick that closed a name, and opens for one that began a name', async () => {
    // `My Table`| : Enter would put a name behind the finished one.
    expect(await list('select * from `My Table`', { backtick: true })).toEqual([])
    expect(await list('select `My Table`.`Order Id`', { backtick: true })).toEqual([])
    // `| : the editor has closed it, and the names open.
    expect(await list('select * from `|`', { backtick: true })).toEqual(expect.arrayContaining(['film', '`My Table`']))
    expect(await list('select * from film where `|`', { backtick: true })).toContain('title')
    expect(await list('select * from `', { backtick: true })).toContain('film')
  })

  it('offers procedures after CALL and where one is dropped, functions where an expression fits', async () => {
    for (const text of ['call ', 'call sakila.', 'CALL fi', 'drop procedure ', 'drop procedure if exists ', 'alter procedure ',
      'show create procedure ']) {
      const items = await list(text)
      expect(items, text).toContain('film_in_stock')
      expect(items, text).not.toContain('inventory_in_stock')
      expect(items, text).not.toContain('film')
    }
    // A function named like a keyword is called in backticks: SELECT code() fails on both servers.
    expect((await list('select cod'))[0]).toBe('`code`')
    for (const text of ['select ', 'select * from film where ', 'drop function ']) {
      const items = await list(text)
      expect(items, text).toContain('inventory_in_stock')
      expect(items, text).not.toContain('film_in_stock')
    }
  })

  it('offers only the target\'s columns in an INSERT\'s list', async () => {
    for (const text of ['insert into film (', 'insert into film (title, ', 'insert ignore into sakila.film (', 'replace into film (le', 'insert into `film` (`le']) {
      const items = await list(text)
      expect(items, text).toEqual(expect.arrayContaining(['length']))
      expect(items, text).not.toContain('first_name')
      expect(items, text).not.toContain('film')
    }
  })

  it('reads a script with DELIMITER and procedures', async () => {
    const script = 'DELIMITER $$\nCREATE PROCEDURE p()\nBEGIN\n  SELECT * FROM film WHERE ti|;\nEND$$\nDELIMITER ;\nSELECT 1;'
    expect((await list(script))[0]).toBe('title')
    const after = 'DELIMITER $$\nCREATE PROCEDURE p() BEGIN SELECT * FROM actor; END$$\nDELIMITER ;\nSELECT * FROM film WHERE ti'
    expect((await list(after))[0]).toBe('title')
    expect(await list(after)).not.toContain('first_name')
  })

  it('takes a comment as a comment', async () => {
    expect((await list('select * from film # where actor\nwhere ti'))[0]).toBe('title')
    expect((await list('select * from film -- x\nwhere ti'))[0]).toBe('title')
    expect((await list('select /*! STRAIGHT_JOIN */ ti| from film'))[0]).toBe('title')
  })

  it('offers nothing in a comment or a string, whatever opened the list', async () => {
    for (const text of ['select * from film f -- f.', 'select * from film f # f.', 'select * from film f /* f.', "select * from film f where title = 'f.",
      'select * from film f where title = "f.', '-- rows from ', '# rows from ', "select * from film where title = 'ti", 'select 1 -- f.|\nfrom film f',
      "select * from film f where title = 'x `ti"]) {
      expect(await list(text), text).toEqual([])
      expect(await list(text, { space: text.endsWith(' ') }), text).toEqual([])
    }
    // After one that is closed as anywhere else, and in an executable comment, which is code.
    expect((await list('select * from film f -- f.\nwhere f.ti'))[0]).toBe('title')
    expect((await list("select * from film f where 'f.' = f.ti"))[0]).toBe('title')
    expect((await list('select /*! f.ti| */ 1 from film f'))[0]).toBe('title')
    expect((await list('select * from `Fi'))[0]).toBe('Film')
  })

  it('stays closed for the alias of a changed table, and after a typed space that names nothing', async () => {
    for (const text of ['delete from film a', 'update film f', 'update low_priority film f']) {
      expect(await list(text), text).toEqual([])
    }
    expect(await list('select * from film ', { space: true })).toEqual([])
    expect(await list('select * from ', { space: true })).toContain('film')
    expect(await list('call ', { space: true })).toContain('film_in_stock')
  })
})
