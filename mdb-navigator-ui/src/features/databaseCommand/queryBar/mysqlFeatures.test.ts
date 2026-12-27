import { describe, expect, it } from 'vitest'
import { DatabaseFeature } from '../../../models/connect/databaseFeature'
import { ServerType } from '../../../types/serverTypeOptions'
import { NodeType } from '../../databaseTreeView/NodeType'
import { treeMenuItems } from '../../databaseTreeView/menuItems'
import { queryBarActions } from './queryBarActions'

// A connection with RunQueries and nothing else, as MySQL and MariaDB had in 2.10b (2.10a had none). Since 2.10h they also declare
// Scripts, Autocomplete, Assistant, Diagram and Plan (MySqlProvider.cs); this checks what the UI does without them.
const features = new Set<DatabaseFeature>(['RunQueries'])

describe('a connection with only RunQueries (what MySQL and MariaDB had in 2.10b)', () => {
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
