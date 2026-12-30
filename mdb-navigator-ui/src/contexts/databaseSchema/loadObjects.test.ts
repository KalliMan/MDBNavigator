import { describe, expect, it } from 'vitest'
import { DatabaseSchemaActions, DatabaseSchemaActionTypes, DatabaseSchemaErrorScope } from './DatabaseSchemaActionTypes'
import { loadObjects, LoadTarget } from './loadObjects'

const tables: LoadTarget = { connectionId: 'c', databaseName: 'shop', scope: DatabaseSchemaErrorScope.Tables }

function tableList(name: string): Extract<DatabaseSchemaActions, { type: DatabaseSchemaActionTypes.FetchedTables }> {
  return {
    type: DatabaseSchemaActionTypes.FetchedTables,
    payload: { connectionId: 'c', databaseName: 'shop', tables: [{ databaseSchema: 'shop', name, isPartition: false }] },
  }
}

// A request whose answer comes when the test says so.
function request(dispatched: DatabaseSchemaActions[], target: LoadTarget, action: DatabaseSchemaActions) {
  let answer: () => void = () => undefined
  let fail: (error: Error) => void = () => undefined
  const fetched = new Promise<DatabaseSchemaActions>((resolve, reject) => {
    answer = () => resolve(action)
    fail = reject
  })
  const done = loadObjects(a => dispatched.push(a), target, () => fetched)
  return { answer: () => { answer(); return done }, fail: (message: string) => { fail(new Error(message)); return done } }
}

const shown = (dispatched: DatabaseSchemaActions[]) => dispatched.filter(action => action.type !== DatabaseSchemaActionTypes.Loading)

describe('loadObjects', () => {
  it('shows an answer and returns it', async () => {
    const dispatched: DatabaseSchemaActions[] = []
    expect(await request(dispatched, tables, tableList('a')).answer()).toEqual(tableList('a'))
    expect(dispatched.map(action => action.type)).toEqual([DatabaseSchemaActionTypes.Loading, DatabaseSchemaActionTypes.FetchedTables])
  })

  // Two quick runs that both change the tree: the first one's answer is late.
  it('never shows an older answer over a newer one', async () => {
    const dispatched: DatabaseSchemaActions[] = []
    const first = request(dispatched, tables, tableList('old'))
    const second = request(dispatched, tables, tableList('new'))

    expect(await second.answer()).toEqual(tableList('new'))
    // Whoever asked still gets it.
    expect(await first.answer()).toEqual(tableList('old'))

    expect(shown(dispatched)).toEqual([tableList('new')])
  })

  it('leaves out an older answer that comes first too: a newer one is on its way', async () => {
    const dispatched: DatabaseSchemaActions[] = []
    const first = request(dispatched, tables, tableList('old'))
    const second = request(dispatched, tables, tableList('new'))

    await first.answer()
    expect(shown(dispatched)).toEqual([])
    await second.answer()
    expect(shown(dispatched)).toEqual([tableList('new')])
  })

  it('never shows an older error over a newer answer', async () => {
    const dispatched: DatabaseSchemaActions[] = []
    const first = request(dispatched, tables, tableList('old'))
    const second = request(dispatched, tables, tableList('new'))

    await second.answer()
    expect(await first.fail('too late')).toBeNull()

    expect(shown(dispatched)).toEqual([tableList('new')])
  })

  it('keeps an error with what it belongs to', async () => {
    const dispatched: DatabaseSchemaActions[] = []
    const target = { ...tables, scope: DatabaseSchemaErrorScope.TableDefinition, databaseSchema: 'shop', tableName: 'films' }

    expect(await request(dispatched, target, tableList('a')).fail('no luck')).toBeNull()

    expect(shown(dispatched)).toEqual([{ type: DatabaseSchemaActionTypes.Error, payload: { message: 'no luck', ...target } }])
  })

  // Another list, another database, another connection, another table.
  it('tells the requests for different things apart', async () => {
    const definition = { ...tables, scope: DatabaseSchemaErrorScope.TableDefinition, databaseSchema: 'shop', tableName: 'films' }
    const targets: LoadTarget[] = [tables, { ...tables, scope: DatabaseSchemaErrorScope.Views }, { ...tables, databaseName: 'other' },
      { ...tables, connectionId: 'd' }, definition, { ...definition, tableName: 'people' }]
    const dispatched: DatabaseSchemaActions[] = []
    const requests = targets.map((target, i) => request(dispatched, target, tableList(`${i}`)))

    for (const one of requests.reverse()) {
      await one.answer()
    }

    expect(shown(dispatched)).toHaveLength(targets.length)
  })
})
