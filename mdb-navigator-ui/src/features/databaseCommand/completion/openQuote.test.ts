import { describe, expect, it } from 'vitest'
import { openQuoteRange } from './openQuote'

describe('openQuoteRange', () => {
  it('starts at the opening quote and ends at the cursor', () => {
    // select * from "Mi|   (the quote is column 15, the cursor column 18)
    expect(openQuoteRange('select * from "Mi', 18)).toEqual({ startColumn: 15, endColumn: 18 })
  })

  it('reaches over the quote the editor closed by itself', () => {
    expect(openQuoteRange('select * from "Mi"', 18)).toEqual({ startColumn: 15, endColumn: 19 })
  })

  it('works right after the opening quote', () => {
    expect(openQuoteRange('select * from "', 16)).toEqual({ startColumn: 15, endColumn: 16 })
  })

  it('counts a quoted name with a space in it', () => {
    expect(openQuoteRange('select * from "Mixed C', 22)).toEqual({ startColumn: 15, endColumn: 22 })
  })

  it('is null outside a quote', () => {
    expect(openQuoteRange('select * from act', 18)).toBeNull()
    expect(openQuoteRange('select * from "Mixed Case" a', 28)).toBeNull()
    expect(openQuoteRange('', 1)).toBeNull()
  })

  it('handles the part after a dot, and doubled quotes inside a name', () => {
    const line = 'select * from "Smoke ""Quoted""".' + '"Mi'
    expect(openQuoteRange(line, line.length + 1)).toEqual({ startColumn: 34, endColumn: line.length + 1 })
  })
})
