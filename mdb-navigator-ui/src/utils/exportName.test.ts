import { describe, expect, it } from 'vitest'
import { exportName } from './exportName'

describe('exportName', () => {
  const at = new Date(2027, 0, 2, 14, 15, 0)

  it('writes the database, what it is and the local time', () => {
    expect(exportName('pagila', 'diagram', at, 'png')).toBe('pagila_diagram_20270102_141500.png')
  })

  it('pads every part of the date and time', () => {
    expect(exportName('pagila', 'diagram', new Date(2027, 2, 4, 5, 6, 7), 'svg')).toBe('pagila_diagram_20270304_050607.svg')
  })

  it('replaces other characters in the database name, a run of them by one _', () => {
    expect(exportName('my db/1: <x>', 'diagram', at, 'svg')).toBe('my_db_1_x__diagram_20270102_141500.svg')
    expect(exportName('Ünï-code_1', 'diagram', at, 'svg')).toBe('_n_-code_1_diagram_20270102_141500.svg')
  })

  it('replaces them in a schema name too', () => {
    expect(exportName('shop', 'sales "eu".x_diagram', at, 'png')).toBe('shop_sales_eu_x_diagram_20270102_141500.png')
  })

  it('falls back to "query" when there is no database name', () => {
    expect(exportName('', 'diagram', at, 'png')).toBe('query_diagram_20270102_141500.png')
  })
})
