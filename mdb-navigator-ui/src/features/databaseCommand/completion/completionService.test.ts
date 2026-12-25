import type { languages } from 'monaco-editor/esm/vs/editor/edcore.main'
import { beforeAll, describe, expect, it, vi } from 'vitest'
// Comes with monaco-sql-languages: the parser its worker runs.
import { PostgreSQL } from 'dt-sql-parser/dist/parser/postgresql'
import type { CompletionSchema } from '../../../models/schema/completion/completionSchema'
import { completionService } from './completionService'
import { loadEditorOrder, type EditorOrder } from './editorOrder.testing'

const schema = vi.hoisted((): CompletionSchema => {
  const table = (inSchema: string, name: string, ...columns: string[]) =>
    ({ schema: inSchema, name, kind: 'table' as const, columns: columns.map(column => ({ name: column, dataType: 'text' })) })
  return {
    connectionId: 'c1',
    databaseName: 'shop',
    searchPath: ['public'],
    schemas: ['archive', 'public'],
    relations: [
      table('archive', 'film', 'archive_id'), table('public', 'actor', 'actor_id', 'first_name'),
      table('public', 'film', 'id', 'title', 'length'), table('public', 'Film', 'Other'),
      table('public', 'film_new', 'id', 'title'),
    ],
    functions: [{ schema: 'public', name: 'title_of', kind: 'function' }, { schema: 'public', name: 'fill', kind: 'procedure' }],
    truncated: false,
  }
})
// Monaco itself needs a browser. The kinds as names, so that they can be read here.
vi.mock('monaco-editor/esm/vs/editor/edcore.main', () => ({
  languages: { CompletionItemKind: { Field: 'column', Class: 'table', Interface: 'view', Module: 'schema', Function: 'function', Variable: 'variable', Keyword: 'keyword' } },
}))
vi.mock('./completionSchemaCache', () => ({ getCompletionSchema: () => Promise.resolve(schema) }))
vi.mock('./editorTargets', () => ({ editorTargetOf: () => ({ connectionId: 'c1', databaseName: 'shop' }) }))

let editorOrder: EditorOrder
beforeAll(async () => { editorOrder = await loadEditorOrder() }, 60_000)

const parser = new PostgreSQL()

// What the editor lists at the end of the text, the first one being what Enter takes. Asked as the library's worker does.
async function list(text: string, { space = false } = {}): Promise<string[]> {
  const position = { lineNumber: 1, column: text.length + 1 }
  const suggestions = parser.getSuggestionAtCaretPosition(text, position)
  const entities = suggestions?.syntax.length ? parser.getAllEntities(text, position) : null
  const model = { getLineContent: () => text, getValue: () => text, getOffsetAt: () => text.length, uri: 'tab' }
  const context = { triggerKind: 0, triggerCharacter: space ? ' ' : undefined } as languages.CompletionContext
  const items = await completionService(model as never, position as never, context as never, suggestions, entities, [])
  return editorOrder(items as never, /(?:"[^"]*|[\w$]*)$/.exec(text)?.[0] ?? '').map(item => item.insertText)
}

describe('completionService', () => {
  it('takes the table a plain name means, also where the parser couldn\'t fit the text into a statement', async () => {
    for (const text of ['select * from ', 'drop table ', 'update ', 'delete from ', 'truncate table ', 'insert into ']) {
      for (const typed of ['fil', 'film', 'FILM', 'Film', '"film']) {
        expect((await list(text + typed))[0], text + typed).toBe('film')
      }
    }
    expect((await list('drop table "Film'))[0]).toBe('"Film"')
    expect(await list('drop table archive.')).toEqual(['film'])
  })

  it('offers the columns wherever an expression fits', async () => {
    for (const [text, first] of [
      ['select * from film where id', 'id'],
      ['delete from film where id', 'id'],
      ['delete from film where id = 1 and ti', 'title'],
      ['delete from only film where id', 'id'],
      ['update film set ti', 'title'],
      ['update film set title = ti', 'title'],
      ['update film set title = 1 where id', 'id'],
      ['delete from film f using actor a where fi', 'first_name'],
      ['merge into film f using actor a on le', 'length'],
      ['merge into film f using actor a on fi', 'first_name'],
      ['create index on film (ti', 'title'],
      ['create unique index concurrently if not exists i on film using btree (length, ti', 'title'],
    ]) {
      expect((await list(text))[0], text).toBe(first)
    }
    expect(await list('delete from archive.film where ', { space: true })).toContain('archive_id')
  })

  it('gives a column two tables have its table, except where only its own name may stand', async () => {
    for (const [text, first] of [
      ['select * from film f join film_new n on f.id = n.id where ti', 'f.title'],
      ['select * from film f join film_new n on f.id = n.id order by ti', 'f.title'],
      ['merge into film f using film_new n on f.id = n.id when matched then update set title = ti', 'f.title'],
      ['merge into film f using film_new n on f.id = n.id when matched then update set ti', 'title'],
      ['merge into film f using film_new n on f.id = n.id when not matched then insert (ti', 'title'],
      ['select * from film f join film_new n using (ti', 'title'],
    ]) {
      expect((await list(text))[0], text).toBe(first)
    }
  })

  it('does not take a statement above for the table\'s alias', async () => {
    expect((await list('/* delete from film */ delete from film where ti'))[0]).toBe('title')
    expect((await list('select * from film delete from film where ti'))[0]).toBe('title')
  })

  it('offers no columns where only a function can be named', async () => {
    for (const text of ['call ', 'drop function ', 'alter function ', 'create trigger t before update on film for each row execute function ',
      'select * from film join ', 'delete from film using ']) {
      const items = await list(text)
      expect(items, text).toContain('title_of')
      expect(items, text).not.toContain('title')
    }
  })

  it('offers nothing in a comment or a string, whatever opened the list', async () => {
    for (const text of ['select * from film f -- f.', 'select * from film f /* f.', "select * from film f where title = 'f.", '-- rows from ',
      "select * from film where title = 'ti"]) {
      expect(await list(text), text).toEqual([])
      expect(await list(text, { space: text.endsWith(' ') }), text).toEqual([])
    }
    // After one that is closed, and in a quoted name, as anywhere else.
    expect((await list('select * from film f /* f. */ where f.ti'))[0]).toBe('title')
    expect((await list("select * from film f where 'f.' = f.ti"))[0]).toBe('title')
    expect(await list('select * from "Fi')).toContain('"Film"')
  })

  it('stays closed for the alias of a changed table', async () => {
    for (const text of ['delete from film a', 'update film f', 'delete from archive.film a', 'update only film f', 'merge into film f']) {
      expect(await list(text), text).toEqual([])
    }
    expect(await list('select * from film f')).not.toEqual([])
    expect(await list('update only f')).toContain('film')
    expect(await list('create trigger t before update on f')).toContain('film')
  })
})
