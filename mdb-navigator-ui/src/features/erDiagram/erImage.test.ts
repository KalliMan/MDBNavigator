import { describe, expect, it } from 'vitest'
import { pngScale } from './erImage'

// diagramSvg and svgToPng need a browser (computed styles, a canvas), so only the size rule is tested here.
describe('pngScale', () => {
  it('draws a small diagram with 2 pixels per unit', () => {
    expect(pngScale(1200, 800)).toBe(2)
  })

  it('keeps a long diagram within 16,000 pixels a side', () => {
    expect(pngScale(40_000, 100)).toBe(0.4)
    expect(pngScale(100, 40_000)).toBe(0.4)
    expect(pngScale(8000, 100)).toBe(2)
  })

  it('keeps a huge diagram within 40 million pixels', () => {
    const scale = pngScale(10_000, 10_000)
    expect(scale).toBeCloseTo(Math.sqrt(0.4), 10)
    expect(Math.floor(10_000 * scale) * Math.floor(10_000 * scale)).toBeLessThanOrEqual(40_000_000)
  })

  it('takes the strictest of the limits', () => {
    // 20,000 × 20,000: the side allows 0.8, the area only about 0.32.
    expect(pngScale(20_000, 20_000)).toBeLessThan(0.32)
  })
})
