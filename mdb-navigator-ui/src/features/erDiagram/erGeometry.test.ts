import { describe, expect, it } from 'vitest'
import { fitTransform, relationPath, relationSides, rowAnchor, zoomAt } from './erGeometry'
import { HEADER_HEIGHT, ROW_HEIGHT } from './erLayout'

const box = { x: 100, y: 50, width: 200, height: 100 }

describe('rowAnchor', () => {
  it('is the middle of the row on the left or right edge', () => {
    expect(rowAnchor(box, 0, 'left')).toEqual({ x: 100, y: 50 + HEADER_HEIGHT + ROW_HEIGHT / 2 })
    expect(rowAnchor(box, 2, 'right')).toEqual({ x: 300, y: 50 + HEADER_HEIGHT + 2 * ROW_HEIGHT + ROW_HEIGHT / 2 })
  })
})

describe('relationSides', () => {
  it('goes from the left side to the right side of a table wholly to the left', () => {
    expect(relationSides(box, { x: 0, y: 0, width: 100, height: 50 })).toEqual({ from: 'left', to: 'right' })
  })

  it('goes from the right side to the left side of a table wholly to the right', () => {
    expect(relationSides(box, { x: 300, y: 0, width: 100, height: 50 })).toEqual({ from: 'right', to: 'left' })
  })

  it('uses both right sides when the columns overlap', () => {
    expect(relationSides(box, { x: 150, y: 300, width: 100, height: 50 })).toEqual({ from: 'right', to: 'right' })
  })

  it('uses both right sides for a table and itself', () => {
    expect(relationSides(box, box)).toEqual({ from: 'right', to: 'right' })
  })
})

describe('relationPath', () => {
  it('starts and ends at the anchors', () => {
    const path = relationPath({ x: 10, y: 20 }, 'right', { x: 210, y: 120 }, 'left')
    expect(path.startsWith('M 10 20 C ')).toBe(true)
    expect(path.endsWith(' 210 120')).toBe(true)
  })

  it('leaves and arrives horizontally, half the distance out', () => {
    expect(relationPath({ x: 0, y: 0 }, 'right', { x: 200, y: 100 }, 'left')).toBe('M 0 0 C 100 0 100 100 200 100')
    expect(relationPath({ x: 200, y: 0 }, 'left', { x: 0, y: 100 }, 'right')).toBe('M 200 0 C 100 0 100 100 0 100')
  })

  it('goes out at least 40 px', () => {
    expect(relationPath({ x: 0, y: 0 }, 'right', { x: 20, y: 100 }, 'left')).toBe('M 0 0 C 40 0 -20 100 20 100')
  })

  it('loops 60 px outward when both ends are on the same side', () => {
    expect(relationPath({ x: 300, y: 10 }, 'right', { x: 300, y: 50 }, 'right')).toBe('M 300 10 C 360 10 360 50 300 50')
    expect(relationPath({ x: 0, y: 10 }, 'left', { x: 0, y: 50 }, 'left')).toBe('M 0 10 C -60 10 -60 50 0 50')
  })
})

describe('fitTransform', () => {
  it('shrinks big content to fit with a 24 px margin and centres it', () => {
    const t = fitTransform({ width: 2000, height: 1000 }, { width: 1048, height: 800 })
    expect(t.k).toBeCloseTo(0.5)
    expect(t.x).toBeCloseTo(24)
    expect(t.y).toBeCloseTo(150)
  })

  it('never scales above 1', () => {
    const t = fitTransform({ width: 100, height: 100 }, { width: 1000, height: 800 })
    expect(t.k).toBe(1)
    expect(t.x).toBe(450)
    expect(t.y).toBe(350)
  })

  it('does not fail for no content', () => {
    expect(fitTransform({ width: 0, height: 0 }, { width: 800, height: 600 })).toEqual({ x: 0, y: 0, k: 1 })
  })

  it('stops at the smallest zoom for a huge diagram', () => {
    expect(fitTransform({ width: 100000, height: 100000 }, { width: 800, height: 600 }).k).toBe(0.1)
  })
})

describe('zoomAt', () => {
  it('keeps the point under the pointer still', () => {
    const before = { x: 30, y: -20, k: 0.8 }
    const point = { x: 400, y: 250 }
    const after = zoomAt(before, point, 1.1)
    // The diagram coordinate under the point is the same before and after.
    expect((point.x - before.x) / before.k).toBeCloseTo((point.x - after.x) / after.k)
    expect((point.y - before.y) / before.k).toBeCloseTo((point.y - after.y) / after.k)
    expect(after.k).toBeCloseTo(0.88)
  })

  it('stops at 2.5', () => {
    expect(zoomAt({ x: 0, y: 0, k: 2.4 }, { x: 0, y: 0 }, 2).k).toBe(2.5)
  })

  it('stops at 0.1', () => {
    expect(zoomAt({ x: 0, y: 0, k: 0.11 }, { x: 0, y: 0 }, 0.5).k).toBe(0.1)
  })
})
