import { describe, expect, it } from 'vitest'
import { DATABASE_FEATURES, DatabaseFeature } from '../../models/connect/databaseFeature'
import { NodeType } from './NodeType'
import { treeMenuItems } from './menuItems'

// PostgreSQL has every feature; a server type that is still being built has none (MongoDB after 2.15a); the third lacks only Copy Table.
const ALL = new Set<DatabaseFeature>(DATABASE_FEATURES)
const NONE = new Set<DatabaseFeature>()
const NO_COPY = new Set<DatabaseFeature>(DATABASE_FEATURES.filter(f => f !== 'CopyTable'))

describe('treeMenuItems', () => {
  it('offers PostgreSQL everything, as before', () => {
    expect(treeMenuItems(NodeType.Servers, ALL, false)).toEqual(['NewConnection'])
    expect(treeMenuItems(NodeType.Server, ALL, false)).toEqual(['Disconnect', 'Reconnect', 'ServerActivity'])
    expect(treeMenuItems(NodeType.Database, ALL, false)).toEqual(['NewQuery', 'ShowDiagram'])
    expect(treeMenuItems(NodeType.Tables, ALL, false)).toEqual(['CreateNewTable', 'ImportCsv', 'ImportExcel', 'NewQuery', 'Refresh'])
    expect(treeMenuItems(NodeType.Table, ALL, false)).toEqual([
      'SelectTop100', 'SelectAll', 'EditData', 'CopyTable', 'ImportCsv', 'ImportExcel',
      'Separator', 'CreateTableScript', 'DropTableScript',
      'Separator', 'InsertRowsScript',
    ])
    expect(treeMenuItems(NodeType.StoredProcedures, ALL, false)).toEqual(['CreateNewProcedure', 'Refresh'])
    expect(treeMenuItems(NodeType.Functions, ALL, false)).toEqual(['CreateNewFunction', 'Refresh'])
    expect(treeMenuItems(NodeType.Views, ALL, false)).toEqual(['CreateNewView', 'Refresh'])
    for (const type of [NodeType.StoredProcedure, NodeType.Function, NodeType.View]) {
      expect(treeMenuItems(type, ALL, false)).toEqual(['QueryDefinition', 'DropScript'])
    }
  })

  it("keeps a guest's menu as before", () => {
    expect(treeMenuItems(NodeType.Server, ALL, true)).toEqual(['Disconnect', 'Reconnect'])
    expect(treeMenuItems(NodeType.Table, ALL, true)).toEqual([
      'SelectTop100', 'SelectAll', 'ImportCsv', 'ImportExcel',
      'Separator', 'CreateTableScript', 'DropTableScript',
      'Separator', 'InsertRowsScript',
    ])
  })

  it('offers a guest Copy Table when there is a review to see', () => {
    expect(treeMenuItems(NodeType.Table, ALL, true, true)).toEqual([
      'SelectTop100', 'SelectAll', 'CopyTable', 'ImportCsv', 'ImportExcel',
      'Separator', 'CreateTableScript', 'DropTableScript',
      'Separator', 'InsertRowsScript',
    ])
    // Whatever the server type can do within itself.
    expect(treeMenuItems(NodeType.Table, NO_COPY, true, true)).toContain('CopyTable')
  })

  it("does not ask for a review target when the user isn't a guest", () => {
    expect(treeMenuItems(NodeType.Table, ALL, false, false)).toContain('CopyTable')
    expect(treeMenuItems(NodeType.Table, NO_COPY, false, true)).not.toContain('CopyTable')
  })

  it('offers Copy Table for a table that only another server type can take', () => {
    expect(treeMenuItems(NodeType.Table, NO_COPY, false, false, true)).toContain('CopyTable')
    // For a guest it is the review that counts.
    expect(treeMenuItems(NodeType.Table, NO_COPY, true, false, true)).not.toContain('CopyTable')
  })

  it('offers a server type without features only browsing', () => {
    expect(treeMenuItems(NodeType.Server, NONE, false)).toEqual(['Disconnect', 'Reconnect'])
    expect(treeMenuItems(NodeType.Database, NONE, false)).toEqual([])
    expect(treeMenuItems(NodeType.Tables, NONE, false)).toEqual(['Refresh'])
    // No separator is left over.
    expect(treeMenuItems(NodeType.Table, NONE, false)).toEqual([])
    for (const type of [NodeType.StoredProcedures, NodeType.Functions, NodeType.Views]) {
      expect(treeMenuItems(type, NONE, false)).toEqual(['Refresh'])
    }
    expect(treeMenuItems(NodeType.StoredProcedure, NONE, false)).toEqual([])
    expect(treeMenuItems(NodeType.View, NONE, false)).toEqual([])
  })

  it('offers a new query where queries run', () => {
    const queries = new Set<DatabaseFeature>(['RunQueries'])
    expect(treeMenuItems(NodeType.Database, queries, false)).toEqual(['NewQuery'])
    expect(treeMenuItems(NodeType.Tables, queries, false)).toEqual(['NewQuery', 'Refresh'])
  })

  it("hides only Copy Table when the server type can't copy", () => {
    expect(treeMenuItems(NodeType.Table, NO_COPY, false)).toEqual([
      'SelectTop100', 'SelectAll', 'EditData', 'ImportCsv', 'ImportExcel',
      'Separator', 'CreateTableScript', 'DropTableScript',
      'Separator', 'InsertRowsScript',
    ])
  })

  it('drops the first separator when the first group is empty', () => {
    expect(treeMenuItems(NodeType.Table, new Set<DatabaseFeature>(['Scripts']), true)).toEqual([
      'CreateTableScript', 'DropTableScript',
      'Separator', 'InsertRowsScript',
    ])
  })

  it('hides nothing for an unknown connection', () => {
    const types = [
      NodeType.Servers, NodeType.Server, NodeType.Database, NodeType.Tables, NodeType.Table,
      NodeType.StoredProcedures, NodeType.Functions, NodeType.Views,
      NodeType.StoredProcedure, NodeType.Function, NodeType.View,
    ]
    for (const type of types) {
      expect(treeMenuItems(type, null, false)).toEqual(treeMenuItems(type, ALL, false))
    }
  })

  it('has no menu for other nodes', () => {
    expect(treeMenuItems(NodeType.TableColumn, ALL, false)).toEqual([])
    expect(treeMenuItems(NodeType.Loader, ALL, false)).toEqual([])
    expect(treeMenuItems(undefined, ALL, false)).toEqual([])
  })
})
