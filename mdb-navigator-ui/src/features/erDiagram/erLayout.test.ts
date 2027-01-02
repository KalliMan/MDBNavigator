import { describe, expect, it } from 'vitest'
import { ErRelationModel, ErRow, ErTableModel, tableKey } from './erModel'
import { Box, CHAR_WIDTH, cutText, fitRowText, HEADER_HEIGHT, layoutDiagram, MAX_TABLE_WIDTH, MIN_TABLE_WIDTH, ROW_HEIGHT, tableSize, TABLE_PADDING_BOTTOM } from './erLayout'

function row(label: string, type = 'integer'): ErRow {
  return { column: { name: label, dataType: type, isNullable: false, isPrimaryKey: false }, label, type, isPrimaryKey: false, isForeignKey: false }
}

function model(name: string, rowCount = 2, title = name): ErTableModel {
  return { key: tableKey('public', name), schema: 'public', name, title, rows: Array.from({ length: rowCount }, (_, i) => row(`c${i}`)) }
}

function relation(from: ErTableModel, to: ErTableModel, name = 'fk'): ErRelationModel {
  return { key: `${from.key}.${name}`, name, fromKey: from.key, toKey: to.key, fromRow: 0, toRow: 0, nullable: false, tooltip: name }
}

function overlap(a: Box, b: Box): boolean {
  return a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height
}

describe('tableSize', () => {
  it('is as high as the header, the rows and the bottom padding', () => {
    expect(tableSize(model('t', 3)).height).toBe(HEADER_HEIGHT + 3 * ROW_HEIGHT + TABLE_PADDING_BOTTOM)
  })

  it('is at least the minimum width for short names', () => {
    expect(tableSize(model('t', 1)).width).toBe(MIN_TABLE_WIDTH)
  })

  it('grows with the longest "name  type" line, 44 px wider than its text', () => {
    const t = model('t', 0)
    t.rows = [row('a_column_name', 'character varying(50)')]
    const chars = 'a_column_name  character varying(50)'.length
    expect(tableSize(t).width).toBe(chars * CHAR_WIDTH + 44)
  })

  it('is at most the maximum width', () => {
    const t = model('t', 0)
    t.rows = [row('x'.repeat(100))]
    expect(tableSize(t).width).toBe(MAX_TABLE_WIDTH)
  })
})

describe('layoutDiagram', () => {
  it('lays out nothing for no tables', () => {
    const result = layoutDiagram([], [])
    expect(result.boxes.size).toBe(0)
    expect(result.width).toBe(0)
    expect(result.height).toBe(0)
  })

  it('puts the referenced table to the left of the referencing one', () => {
    const customers = model('customers')
    const orders = model('orders')
    const items = model('items')
    const { boxes } = layoutDiagram(
      [customers, orders, items],
      [relation(orders, customers), relation(items, orders)],
    )
    const x = (t: ErTableModel) => boxes.get(t.key)!.x
    expect(x(customers)).toBeLessThan(x(orders))
    expect(x(orders)).toBeLessThan(x(items))
  })

  it('leaves no two boxes overlapping, related or not', () => {
    const tables = Array.from({ length: 12 }, (_, i) => model(`t${i}`, 2 + (i % 5)))
    const relations = [
      relation(tables[1], tables[0]), relation(tables[2], tables[0]), relation(tables[3], tables[1]),
      relation(tables[4], tables[1]), relation(tables[5], tables[2]), relation(tables[5], tables[0], 'other'),
    ]
    const { boxes } = layoutDiagram(tables, relations)
    expect(boxes.size).toBe(12)
    const all = [...boxes.values()]
    for (let i = 0; i < all.length; i++) {
      for (let j = i + 1; j < all.length; j++) {
        expect(overlap(all[i], all[j])).toBe(false)
      }
    }
  })

  it('puts tables without relations in a grid under the related block', () => {
    const a = model('a')
    const b = model('b')
    const lone = Array.from({ length: 5 }, (_, i) => model(`lone${i}`))
    const { boxes, height } = layoutDiagram([a, b, ...lone], [relation(b, a)])
    const blockBottom = Math.max(boxes.get(a.key)!.y + boxes.get(a.key)!.height, boxes.get(b.key)!.y + boxes.get(b.key)!.height)
    lone.forEach(t => expect(boxes.get(t.key)!.y).toBeGreaterThanOrEqual(blockBottom))
    // 5 tables: 3 columns, so two rows.
    const rows = new Set(lone.map(t => boxes.get(t.key)!.y))
    expect(rows.size).toBe(2)
    expect(height).toBeGreaterThan(blockBottom)
  })

  it('lays out only unrelated tables as a grid from the top left', () => {
    const tables = Array.from({ length: 4 }, (_, i) => model(`t${i}`))
    const { boxes, width, height } = layoutDiagram(tables, [])
    const all = tables.map(t => boxes.get(t.key)!)
    // 4 tables: 2 columns and 2 rows.
    expect(new Set(all.map(b => b.x)).size).toBe(2)
    expect(new Set(all.map(b => b.y)).size).toBe(2)
    expect(Math.min(...all.map(b => b.x))).toBeGreaterThanOrEqual(0)
    expect(width).toBeGreaterThanOrEqual(Math.max(...all.map(b => b.x + b.width)))
    expect(height).toBeGreaterThanOrEqual(Math.max(...all.map(b => b.y + b.height)))
  })

  it('places a table that only references itself', () => {
    const node = model('node')
    const { boxes } = layoutDiagram([node], [relation(node, node)])
    expect(boxes.get(node.key)).toBeDefined()
  })

  it('places tables joined by two keys', () => {
    const a = model('a')
    const b = model('b')
    const { boxes } = layoutDiagram([a, b], [relation(b, a, 'one'), relation(b, a, 'two')])
    expect(boxes.get(a.key)!.x).toBeLessThan(boxes.get(b.key)!.x)
  })
})

describe('cutText', () => {
  it('keeps a text that fits and ends a longer one with an ellipsis within n characters', () => {
    expect(cutText('abc', 3)).toBe('abc')
    expect(cutText('abcdef', 4)).toBe('abc…')
    expect(cutText('abcdef', 1)).toBe('…')
    expect(cutText('abcdef', 0)).toBe('')
  })

  it("doesn't cut an emoji in half", () => {
    expect(cutText('ab😀cd', 4)).toBe('ab…')
    expect(cutText('ab😀cd', 5)).toBe('ab😀…')
  })
})

describe('fitRowText', () => {
  it('keeps both when they fit, with two characters between them', () => {
    expect(fitRowText('id', 'integer', 11)).toEqual({ label: 'id', type: 'integer' })
    expect(fitRowText('id', 'integer', 10)).toEqual({ label: 'id', type: 'integ…' })
  })

  it('cuts the type when the name is short', () => {
    const fitted = fitRowText('id', 'character varying(255)', 16)
    expect(fitted.label).toBe('id')
    expect(fitted.label.length + fitted.type.length).toBeLessThanOrEqual(14)
    expect(fitted.type.endsWith('…')).toBe(true)
  })

  it('cuts the name when the type is short', () => {
    const fitted = fitRowText('a_very_long_column_name_indeed', 'int', 20)
    expect(fitted.type).toBe('int')
    expect(fitted.label.length + fitted.type.length).toBeLessThanOrEqual(18)
    expect(fitted.label.endsWith('…')).toBe(true)
  })

  it('cuts both when both are long, never over the budget', () => {
    const fitted = fitRowText('a_very_long_column_name_indeed', 'character varying(255)', 20)
    expect(fitted.label.length + fitted.type.length).toBeLessThanOrEqual(18)
  })
})
