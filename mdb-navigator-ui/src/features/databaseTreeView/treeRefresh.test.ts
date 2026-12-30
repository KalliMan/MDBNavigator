import { describe, expect, it } from 'vitest'
import type { ChangedObject } from '../../models/databaseCommand/result/commandFinishedResult'
import { treeRefreshAfterRun } from './treeRefresh'

type Loaded = Parameters<typeof treeRefreshAfterRun>[1]

function database(tables: string[] | null, views: string[] | null, definitions: string[] = []): Loaded {
  const place = { connectionId: 'c', databaseName: 'shop' }
  return {
    tablesDetails: tables && { ...place, tables: tables.map(name => ({ databaseSchema: 'shop', name, isPartition: false })) },
    viewsDetails: views && { ...place, dataSource: '', views: views.map(name => ({ databaseSchema: 'shop', name })) },
    tableDefinitionDetails: definitions.map(name => ({ ...place, databaseSchema: 'shop', name, columns: [], indexes: [], constraints: null })),
  }
}

const change = (name: string, kind: ChangedObject['change']): ChangedObject => ({ name, change: kind })
const NOTHING = { tables: false, views: false, definitions: [] }

describe('treeRefreshAfterRun', () => {
  it('loads both lists again when a collection or view was made, dropped or renamed', () => {
    expect(treeRefreshAfterRun([change('films', 'List')], database(['films'], []))).toEqual({ tables: true, views: true, definitions: [] })
  })

  it('loads the list again after a write to a collection the tree does not know', () => {
    expect(treeRefreshAfterRun([change('new', 'Contents')], database(['films'], []))).toEqual({ tables: true, views: false, definitions: [] })
  })

  it('loads nothing again after a write to a collection the tree has', () => {
    expect(treeRefreshAfterRun([change('films', 'Contents')], database(['films'], [], ['films']))).toEqual(NOTHING)
  })

  it('takes a view for known, so a write the server refused loads nothing', () => {
    expect(treeRefreshAfterRun([change('long', 'Contents')], database(['films'], ['long']))).toEqual(NOTHING)
  })

  it('loads a definition again after an index change, once, and only where the tree has it', () => {
    const changes = [change('films', 'Definition'), change('films', 'List'), change('actors', 'Definition')]
    expect(treeRefreshAfterRun(changes, database(['films', 'actors'], null, ['films']))).toEqual({ tables: true, views: false, definitions: ['films'] })
  })

  it('loads the definition of a collection again that was dropped and made by a write', () => {
    // The tree's list no longer has it, but its old definition is still kept.
    expect(treeRefreshAfterRun([change('films', 'Contents')], database([], null, ['films']))).toEqual({ tables: true, views: false, definitions: ['films'] })
  })

  it('leaves alone what the tree has not loaded', () => {
    const changes = [change('films', 'List'), change('films', 'Definition')]
    expect(treeRefreshAfterRun(changes, database(null, null, ['films']))).toEqual(NOTHING)
    expect(treeRefreshAfterRun(changes, undefined)).toEqual(NOTHING)
  })

  it('has nothing to do without changes', () => {
    expect(treeRefreshAfterRun([], database(['films'], ['long'], ['films']))).toEqual(NOTHING)
  })
})
