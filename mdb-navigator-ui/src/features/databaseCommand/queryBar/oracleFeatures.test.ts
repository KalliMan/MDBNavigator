import { describe, expect, it } from 'vitest'
import { DatabaseFeature } from '../../../models/connect/databaseFeature'
import { ServerType } from '../../../types/serverTypeOptions'
import { NodeType } from '../../databaseTreeView/NodeType'
import { treeMenuItems } from '../../databaseTreeView/menuItems'
import { queryBarActions } from './queryBarActions'

// What Oracle declares so far (OracleProvider.cs): running queries, since 2.21b. The rest comes with later steps.
const features = new Set<DatabaseFeature>(['RunQueries'])

describe('an Oracle connection with only RunQueries', () => {
  it('runs, and offers no plan, no Ask AI and no completion', () => {
    const actions = queryBarActions({
      features,
      serverType: ServerType.Oracle,
      isServerConnected: true,
      isHubBusy: false,
      isExecuting: false,
      assistantOn: true,
      disconnectedMessage: 'Disconnected.',
    })

    expect(actions.canExecute).toBe(true)
    expect(actions.executeDisabledReason).toBeUndefined()
    expect(actions.showPlan).toBe(false)
    expect(actions.showAsk).toBe(false)
    expect(actions.canComplete).toBe(false)
  })

  it("leaves a table's menu empty, since the scripts and the rest come with later steps", () => {
    expect(treeMenuItems(NodeType.Table, features, false)).toEqual([])
  })

  it('offers a new query on a schema', () => {
    expect(treeMenuItems(NodeType.Database, features, false)).toContain('NewQuery')
  })
})
