import { describe, expect, it } from 'vitest'
import stylesheet from '../../index.css?raw'
import { assignColors, changeColor, colorRows, countValues, findColoredColumn, leastUsedColor, ROW_COLOR_NAMES } from './rowColors'

// One column of values, each repeated as often as said.
const rowsOf = (...values: [string | null, number][]) =>
  values.flatMap(([value, count]) => Array.from({ length: count }, () => [value]))

// v0 is the most common, v1 the next, and so on.
const descending = (length: number) => countValues(rowsOf(...Array.from({ length }, (_, i): [string, number] => [`v${i}`, length - i])), 0)

const colorsOf = (colors: Map<string, number | null>, values: { text: string }[]) => values.map(v => colors.get(v.text))

describe('countValues', () => {
  it('puts the most common first and keeps the order of first appearance for equal counts', () => {
    const rows = [['b'], ['a'], ['c'], ['a'], ['c'], ['b'], ['d'], ['d'], ['d']]
    expect(countValues(rows, 0)).toEqual([
      { text: 'd', count: 3 }, { text: 'b', count: 2 }, { text: 'a', count: 2 }, { text: 'c', count: 2 },
    ])
  })

  it('leaves out NULL and cells missing from a short row', () => {
    expect(countValues([[1, null], [2], [3, 'x']], 1)).toEqual([{ text: 'x', count: 1 }])
  })

  it('counts values by their text', () => {
    expect(countValues([[true], ['true'], [1], ['1'], [['a']]], 0)).toEqual([
      { text: 'true', count: 2 }, { text: '1', count: 2 }, { text: '["a"]', count: 1 },
    ])
  })
})

describe('findColoredColumn', () => {
  const choice = { columnName: 'rating', columnIndex: 1, colors: new Map<string, number>() }
  const columns = (...names: string[]) => names.map(name => ({ name }))

  it('takes the same place while the name still fits', () => {
    expect(findColoredColumn(columns('rating', 'rating'), choice)).toBe(1)
  })

  it('finds a column that moved', () => {
    expect(findColoredColumn(columns('rating', 'title'), choice)).toBe(0)
    expect(findColoredColumn(columns('id', 'title', 'rating', 'rating'), choice)).toBe(2)
  })

  it('says when the column was renamed or is gone', () => {
    expect(findColoredColumn(columns('id', 'Rating'), choice)).toBe(-1)
    expect(findColoredColumn([], choice)).toBe(-1)
  })
})

describe('assignColors', () => {
  it('gives the colors to the most common values, in order', () => {
    const values = descending(10)
    expect(colorsOf(assignColors(values, new Map()), values)).toEqual([0, 1, 2, 3, 4, 5, 6, 7, undefined, undefined])
  })

  it('keeps what is known, None included, and gives a new value a color nobody uses', () => {
    const values = descending(3)
    const colors = assignColors(values, new Map([['v1', 0], ['v2', null]]))
    expect(colorsOf(colors, values)).toEqual([1, 0, null])
  })

  it('colors no other value when 8 present values have an entry, even if one is None', () => {
    const values = descending(10)
    const known = new Map<string, number | null>(values.slice(0, 8).map((v, i) => [v.text, i]))
    known.set('v3', null)
    expect(assignColors(values, known)).toEqual(known)
  })

  it('counts only present values: two gone from this run make room for two', () => {
    const values = descending(10).filter(v => v.text !== 'v0' && v.text !== 'v1')
    const known = new Map<string, number | null>(descending(8).map((v, i) => [v.text, i]))
    const colors = assignColors(values, known)
    // v2 to v7 are known; v8 and v9 take the colors of the two that are gone, which stay remembered.
    expect(colorsOf(colors, values)).toEqual([2, 3, 4, 5, 6, 7, 0, 1])
    expect(colors.get('v0')).toBe(0)
    expect(colors.get('v1')).toBe(1)
  })

  it('does not change the map it was given', () => {
    const known = new Map<string, number | null>()
    assignColors(descending(2), known)
    expect(known.size).toBe(0)
  })
})

describe('leastUsedColor', () => {
  const legend = (...colors: (number | null)[]) => colors.map(color => ({ color }))

  it('is the first color not in use', () => {
    expect(leastUsedColor([])).toBe(0)
    expect(leastUsedColor(legend(0, 1, null, 3))).toBe(2)
  })

  it('is the one used by the fewest when all are in use', () => {
    expect(leastUsedColor(legend(0, 1, 2, 3, 4, 5, 6, 7, 0, 1, 3))).toBe(2)
  })
})

describe('colorRows', () => {
  it('splits the values into the legend and the others, and colors by value', () => {
    const rows = rowsOf(...Array.from({ length: 9 }, (_, i): [string, number] => [`v${i}`, 9 - i]), [null, 30])
    const coloring = colorRows(rows, 0, new Map([['v1', null]]))
    expect(coloring.column).toBe(0)
    expect(coloring.legend.map(v => [v.text, v.count, v.color])).toEqual([
      ['v0', 9, 0], ['v1', 8, null], ['v2', 7, 1], ['v3', 6, 2], ['v4', 5, 3], ['v5', 4, 4], ['v6', 3, 5], ['v7', 2, 6],
    ])
    expect(coloring.others).toEqual([{ text: 'v8', count: 1 }])
    expect(coloring.colorOf('v0')).toBe(0)
    expect(coloring.colorOf('v1')).toBeNull()
    expect(coloring.colorOf('v8')).toBeNull()
    expect(coloring.colorOf(null)).toBeNull()
    expect(coloring.colorOf(undefined)).toBeNull()
  })

  it('colors an empty text, but never NULL', () => {
    const coloring = colorRows([[''], [null]], 0, new Map())
    expect(coloring.colorOf('')).toBe(0)
    expect(coloring.colorOf(null)).toBeNull()
  })
})

describe('changeColor', () => {
  const rows = rowsOf(...Array.from({ length: 10 }, (_, i): [string, number] => [`v${i}`, 10 - i]))

  it('changes no other row when a value is set to None', () => {
    const before = colorRows(rows, 0, new Map())
    const after = colorRows(rows, 0, changeColor(new Map(), before.legend, 'v3', null))
    expect(after.legend).toEqual(before.legend.map(v => (v.text === 'v3' ? { ...v, color: null } : v)))
    expect(after.others).toEqual(before.others)
  })

  it('keeps what was stored, the colors the legend shows and the change, in that order', () => {
    const stored = new Map([['gone', 5], ['v0', 7]])
    const colors = changeColor(stored, [{ text: 'v0', count: 2, color: 1 }, { text: 'v1', count: 1, color: 2 }], 'v1', 3)
    expect([...colors]).toEqual([['gone', 5], ['v0', 1], ['v1', 3]])
  })

  it('adds a value from outside the legend', () => {
    const before = colorRows(rows, 0, new Map())
    const after = colorRows(rows, 0, changeColor(new Map(), before.legend, 'v9', leastUsedColor(before.legend)))
    expect(after.legend.map(v => v.text)).toEqual([...before.legend.map(v => v.text), 'v9'])
    expect(after.colorOf('v9')).toBe(0)
  })
})

// The tokens in index.css: text must be readable on every row color, in both themes (WCAG 2, 4.5:1).
describe('row color tokens', () => {
  const css = stylesheet.replace(/\/\*[\s\S]*?\*\//g, '')

  function tokens(selector: RegExp): Map<string, string> {
    const block = selector.exec(css)?.[1] ?? ''
    return new Map(Array.from(block.matchAll(/--([\w-]+):\s*(#[0-9a-fA-F]{6});/g), m => [m[1], m[2]]))
  }

  function luminance(hex: string): number {
    const [r, g, b] = [1, 3, 5].map(start => {
      const channel = parseInt(hex.slice(start, start + 2), 16) / 255
      return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4
    })
    return 0.2126 * r + 0.7152 * g + 0.0722 * b
  }

  function contrast(a: string, b: string): number {
    const [high, low] = [luminance(a), luminance(b)].sort((x, y) => y - x)
    return (high + 0.05) / (low + 0.05)
  }

  const themes = [
    { theme: 'light', values: tokens(/:root\s*\{([^}]*)\}/) },
    { theme: 'dark', values: tokens(/:root\.dark\s*\{([^}]*)\}/) },
  ]

  it.each(themes)('has a readable text color on every row color, $theme', ({ values }) => {
    const fg = values.get('fg')
    const muted = values.get('fg-muted')
    const rows = ROW_COLOR_NAMES.map((_, i) => values.get(`row-${i + 1}`))
    const marks = ROW_COLOR_NAMES.map((_, i) => values.get(`row-${i + 1}-mark`))
    // Fails too when the stylesheet wasn't read: Vitest gives an empty text for CSS it isn't told to process.
    expect([fg, muted, ...rows, ...marks]).not.toContain(undefined)
    for (const row of rows) {
      expect(contrast(fg!, row!), `--fg on ${row}`).toBeGreaterThanOrEqual(4.5)
      expect(contrast(muted!, row!), `--fg-muted on ${row}`).toBeGreaterThanOrEqual(4.5)
    }
  })
})
