import { describe, expect, it } from 'vitest'
import { DatabaseDiagram, DiagramColumn, DiagramForeignKey, DiagramTable } from '../../models/schema/diagram/databaseDiagram'
import { ServerType } from '../../types/serverTypeOptions'
import { buildErModel, diagramSchemas, hidesSchema, MAX_ROWS, tableHoverText, tableKey } from './erModel'

function column(name: string, over: Partial<DiagramColumn> = {}): DiagramColumn {
  return { name, dataType: 'integer', isNullable: false, isPrimaryKey: false, ...over }
}

function table(name: string, columns: DiagramColumn[], schema = 'public'): DiagramTable {
  return { schema, name, columns }
}

function key(over: Partial<DiagramForeignKey>): DiagramForeignKey {
  return {
    name: 'fk', fromSchema: 'public', fromTable: 'orders', fromColumns: ['customer_id'],
    toSchema: 'public', toTable: 'customers', toColumns: ['id'], ...over,
  }
}

function diagram(tables: DiagramTable[], foreignKeys: DiagramForeignKey[] = []): DatabaseDiagram {
  return { connectionId: 'c', dataSource: 'd', databaseName: 'db', tables, foreignKeys, truncated: false }
}

const shop = diagram(
  [
    table('customers', [column('id', { isPrimaryKey: true }), column('name', { dataType: 'text' })]),
    table('orders', [column('id', { isPrimaryKey: true }), column('customer_id', { isNullable: true })]),
  ],
  [key({ name: 'orders_customer_id_fkey' })],
)

describe('tableKey', () => {
  it('is the same for the same schema and name and differs when a dot moves', () => {
    expect(tableKey('a', 'b')).toBe(tableKey('a', 'b'))
    expect(tableKey('a.b', 'c')).not.toBe(tableKey('a', 'b.c'))
  })

  it('is safe for quotes and spaces', () => {
    const k = tableKey('Smoke "Quoted"', 'Mixed Case')
    expect(JSON.parse(k)).toEqual(['Smoke "Quoted"', 'Mixed Case'])
  })
})

describe('buildErModel', () => {
  it('marks primary and foreign key columns', () => {
    const { tables } = buildErModel(shop, null)
    const orders = tables.find(t => t.name === 'orders')!
    expect(orders.rows.map(r => [r.label, r.isPrimaryKey, r.isForeignKey])).toEqual([
      ['id', true, false],
      ['customer_id', false, true],
    ])
    expect(tables.find(t => t.name === 'customers')!.rows.every(r => !r.isForeignKey)).toBe(true)
  })

  it('describes a relation from the referencing row to the referenced row', () => {
    const { relations } = buildErModel(shop, null)
    expect(relations).toHaveLength(1)
    expect(relations[0]).toMatchObject({
      name: 'orders_customer_id_fkey',
      fromKey: tableKey('public', 'orders'),
      toKey: tableKey('public', 'customers'),
      fromRow: 1,
      toRow: 0,
      nullable: true,
      tooltip: 'orders.customer_id → customers.id (orders_customer_id_fkey)',
    })
  })

  it('is not nullable when every referencing column is not null', () => {
    const d = diagram(
      [table('a', [column('id')]), table('b', [column('a_id', { isNullable: false })])],
      [key({ fromTable: 'b', fromColumns: ['a_id'], toTable: 'a', toColumns: ['id'] })],
    )
    expect(buildErModel(d, null).relations[0].nullable).toBe(false)
  })

  it('lists all pairs of a key over several columns in one relation', () => {
    const d = diagram(
      [table('p', [column('a'), column('b')]), table('c', [column('x'), column('y')])],
      [key({ name: 'pair', fromTable: 'c', fromColumns: ['x', 'y'], toTable: 'p', toColumns: ['a', 'b'] })],
    )
    const { relations } = buildErModel(d, null)
    expect(relations).toHaveLength(1)
    expect(relations[0].tooltip).toBe('c.x → p.a, c.y → p.b (pair)')
    expect(relations[0].fromRow).toBe(0)
  })

  it('shows "+N more" after the first 24 columns of a long table', () => {
    const columns = Array.from({ length: 30 }, (_, i) => column(`c${i}`))
    const { tables } = buildErModel(diagram([table('wide', columns)]), null)
    const rows = tables[0].rows
    expect(rows).toHaveLength(MAX_ROWS)
    expect(rows[MAX_ROWS - 2].label).toBe('c23')
    expect(rows[MAX_ROWS - 1]).toMatchObject({ column: null, label: '+6 more', type: '' })
  })

  it('keeps all 25 columns of a table that just fits', () => {
    const columns = Array.from({ length: MAX_ROWS }, (_, i) => column(`c${i}`))
    const { tables } = buildErModel(diagram([table('fits', columns)]), null)
    expect(tables[0].rows).toHaveLength(MAX_ROWS)
    expect(tables[0].rows.every(r => r.column !== null)).toBe(true)
  })

  it('ends a relation on the "+N more" row when its column is hidden', () => {
    const columns = Array.from({ length: 30 }, (_, i) => column(`c${i}`))
    const d = diagram(
      [table('wide', columns), table('narrow', [column('id')])],
      [key({ fromTable: 'wide', fromColumns: ['c28'], toTable: 'narrow', toColumns: ['id'] })],
    )
    const { relations } = buildErModel(d, null)
    expect(relations[0].fromRow).toBe(MAX_ROWS - 1)
    expect(relations[0].toRow).toBe(0)
  })

  it('leaves out keys with an end outside the schema filter, and the tables outside it', () => {
    const d = diagram(
      [
        table('customers', [column('id')]),
        table('orders', [column('customer_id')]),
        table('audit', [column('customer_id')], 'log'),
      ],
      [
        key({}),
        key({ name: 'audit_fk', fromSchema: 'log', fromTable: 'audit', toSchema: 'public', toTable: 'customers' }),
      ],
    )
    expect(buildErModel(d, null).relations).toHaveLength(2)
    const filtered = buildErModel(d, 'public')
    expect(filtered.tables.map(t => t.name)).toEqual(['customers', 'orders'])
    expect(filtered.relations.map(r => r.name)).toEqual(['fk'])
    // The audit column has no key left, so it is not marked.
    expect(buildErModel(d, 'log').relations).toEqual([])
    expect(buildErModel(d, 'log').tables[0].rows[0].isForeignKey).toBe(false)
  })

  it('titles tables with their name alone when the diagram shows one schema', () => {
    expect(buildErModel(shop, null).tables.map(t => t.title)).toEqual(['customers', 'orders'])
  })

  it('titles tables with schema.name when the diagram shows several schemas, and by the filter one schema again', () => {
    const d = diagram([table('a', [column('id')]), table('b', [column('id')], 'other')])
    expect(buildErModel(d, null).tables.map(t => t.title)).toEqual(['public.a', 'other.b'])
    expect(buildErModel(d, 'other').tables.map(t => t.title)).toEqual(['b'])
  })

  it('keeps tables with dots and quotes in their names apart', () => {
    const d = diagram([
      table('b.c', [column('id')], 'a'),
      table('c', [column('id')], 'a.b'),
      table('say "hi"', [column('id')], 'a'),
    ])
    const keys = buildErModel(d, null).tables.map(t => t.key)
    expect(new Set(keys).size).toBe(3)
  })

  it('handles a table that references itself', () => {
    const d = diagram(
      [table('node', [column('id'), column('parent_id', { isNullable: true })])],
      [key({ fromTable: 'node', fromColumns: ['parent_id'], toTable: 'node', toColumns: ['id'] })],
    )
    const { relations } = buildErModel(d, null)
    expect(relations[0]).toMatchObject({ fromRow: 1, toRow: 0, fromKey: relations[0].toKey, nullable: true })
  })

  // SQLite: a key may have no name, and two keys of a table may have the same one.
  it('keeps keys without a name, or with the same one, apart', () => {
    const d = diagram(
      [table('customers', [column('id')]), table('orders', [column('customer_id'), column('billed_to')])],
      [key({ name: '' }), key({ name: '', fromColumns: ['billed_to'] }), key({}), key({ fromColumns: ['billed_to'] })],
    )
    const { relations } = buildErModel(d, null)
    expect(new Set(relations.map(r => r.key)).size).toBe(4)
    expect(relations.map(r => r.tooltip)).toEqual([
      'orders.customer_id → customers.id', 'orders.billed_to → customers.id',
      'orders.customer_id → customers.id (fk)', 'orders.billed_to → customers.id (fk)',
    ])
  })

  it('gives an empty diagram no tables and no relations', () => {
    expect(buildErModel(diagram([]), null)).toEqual({ tables: [], relations: [] })
  })
})

describe('the hover text of a table', () => {
  it('has the schema, except for SQLite', () => {
    const [customers] = buildErModel(shop, null).tables
    const textFor = (serverType: ServerType | null) => tableHoverText(customers, hidesSchema(serverType))

    expect(textFor(ServerType.SQLite)).toBe('customers')
    for (const type of [ServerType.PostgreSQL, ServerType.MSSQLServer, ServerType.MySQL, null]) {
      expect(textFor(type)).toBe('public.customers')
    }
  })
})

describe('diagramSchemas', () => {
  it('lists each schema once, in name order', () => {
    const d = diagram([table('a', []), table('b', [], 'audit'), table('c', [])])
    expect(diagramSchemas(d)).toEqual(['audit', 'public'])
  })
})
