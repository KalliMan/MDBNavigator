import { describe, expect, it } from 'vitest'
import { DatabaseFeature } from '../../../models/connect/databaseFeature'
import { ServerType } from '../../../types/serverTypeOptions'
import { NodeType } from '../../databaseTreeView/NodeType'
import { treeMenuItems } from '../../databaseTreeView/menuItems'
import { queryBarActions } from './queryBarActions'

// What Oracle declares so far (OracleProvider.cs). The rest comes with later steps.
const features = new Set<DatabaseFeature>(['RunQueries', 'Scripts', 'Autocomplete', 'Assistant', 'Diagram', 'Plan', 'ServerActivity', 'CancelQuery', 'EditData', 'CopyTable', 'ImportCsv'])

describe('an Oracle connection', () => {
  it('runs, completes names and asks the assistant, and shows plans', () => {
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
    expect(actions.showPlan).toBe(true)
    expect(actions.showAsk).toBe(true)
    expect(actions.canComplete).toBe(true)
  })

  it("offers a table's scripts and its rows, its copy and an import", () => {
    expect(treeMenuItems(NodeType.Table, features, false)).toEqual(expect.arrayContaining(['SelectTop100', 'EditData', 'CopyTable', 'CopyTableToServer', 'ImportCsv', 'ImportExcel']))
  })

  it('offers a new query on a schema, and its diagram', () => {
    expect(treeMenuItems(NodeType.Database, features, false)).toEqual(expect.arrayContaining(['NewQuery', 'ShowDiagram']))
  })

  it("offers the server's activity", () => {
    expect(treeMenuItems(NodeType.Server, features, false)).toContain('ServerActivity')
  })
})
