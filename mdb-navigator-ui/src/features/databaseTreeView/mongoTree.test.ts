import { describe, expect, it } from 'vitest'
import {
  createCollectionFieldNode, createDatabaseNode, createDatabasesFolderNode, createServerNode, createTableColumnsFolderNode, createTableIndexNode, createViewNode,
} from './databaseTreeViewUtils'
import { NodeType } from './NodeType'
import { sqlDialect } from '../../models/connect/sqlDialect'
import { ServerType } from '../../types/serverTypeOptions'

const folder = createDatabasesFolderNode(createServerNode('1', 'MongoDB', true, '#16a34a'), true)

describe("a MongoDB database's folders", () => {
  it('are Collections and Views, and SQL databases keep Tables', () => {
    const names = (type: ServerType) => createDatabaseNode('sakila', folder, false, sqlDialect(type)).nodes!.map(n => n.nodeName)

    expect(names(ServerType.MongoDB)).toEqual(['Collections', 'Views'])
    expect(names(ServerType.MySQL)).toEqual(['Tables', 'Programmability'])
  })

  it('have the node types of tables, so that they load and refresh as tables do', () => {
    const nodes = createDatabaseNode('sakila', folder, false, sqlDialect(ServerType.MongoDB)).nodes!
    expect(nodes.map(n => n.type)).toEqual([NodeType.Tables, NodeType.Views])
  })
})

describe('a collection', () => {
  it('has a folder that says that its fields are sampled', () => {
    expect(createTableColumnsFolderNode(folder, 'Fields', 7).nodeName).toBe('Fields (sampled)')
    expect(createTableColumnsFolderNode(folder, 'Columns').nodeName).toBe('Columns')
    expect(createTableColumnsFolderNode(folder, 'Columns').nodeTitle).toBeUndefined()
  })

  it("keeps the case of a field's type, and says how many documents have it", () => {
    const field = (columnName: string, dataType: string, sampleCount: number) =>
      createCollectionFieldNode({ columnName, dataType, isNullable: true, sampleCount }, 100, folder)

    expect(field('_id', 'objectId', 100)).toMatchObject({ nodeText: '_id objectId', nodeTitle: '_id: objectId, in 100 of 100 sampled documents' })
    expect(field('rating', 'mixed', 40)).toMatchObject({ nodeText: 'rating mixed 40 of 100', type: NodeType.TableColumn })
  })

  it("has an index's keys and options in its tooltip, and a table's index has none", () => {
    expect(createTableIndexNode('title_1', true, 1, {}, folder, 'title: 1 (sparse: true)').nodeTitle).toBe('title_1: title: 1 (sparse: true) (Unique)')
    expect(createTableIndexNode('year_1', false, 0, {}, folder, 'year: 1').nodeTitle).toBe('year_1: year: 1')
    expect(createTableIndexNode('pk_film', true, 2, {}, folder).nodeTitle).toBeUndefined()
  })
})

describe('a view', () => {
  it('shows its source and each stage of its pipeline, also the same one twice', () => {
    const view = createViewNode('sakila', 'film_names', folder, false, { viewOn: 'films', pipeline: ['{ $limit: 5 }', '{ $limit: 5 }'] })

    expect(view.isExpanded).toBe(false)
    expect(view.nodes!.map(n => n.nodeName)).toEqual(['Source: films', '{ $limit: 5 }', '{ $limit: 5 }'])
    expect(new Set(view.nodes!.map(n => n.id)).size).toBe(3)
  })

  it('has nothing under it when the user may not see how it is made, and for the other server types', () => {
    expect(createViewNode('sakila', 'film_names', folder, false, {}).nodes).toEqual([])
    expect(createViewNode('public', 'film_list', folder, true)).toMatchObject({ nodes: [], isExpanded: true })
  })
})
