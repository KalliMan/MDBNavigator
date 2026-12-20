import { describe, expect, it } from 'vitest'
import { DatabaseFeature } from '../../models/connect/databaseFeature'
import { ServerType } from '../../types/serverTypeOptions'
import { NodeType } from '../databaseTreeView/NodeType'
import { treeMenuItems } from '../databaseTreeView/menuItems'
import { queryBarActions } from './queryBarActions'

// What a MySQL or MariaDB connection offers since 2.10b: it runs queries and nothing else yet (2.10a had no features).
const features = new Set<DatabaseFeature>(['RunQueries'])

describe('a connection with only RunQueries (MySQL and MariaDB, 2.10b)', () => {
  it('runs, and offers no plan, no Ask AI and no completion', () => {
    const actions = queryBarActions({
      features,
      serverType: ServerType.MySQL,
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
})
