import { describe, expect, it } from 'vitest'
import { needsDemoConnect } from './guestWorkspace'
import { StoredWorkspace } from './storedWorkspace'

const restored = (demo: boolean[]) =>
  ({ connections: demo.map(d => ({ demo: d })) }) as unknown as StoredWorkspace

describe('needsDemoConnect', () => {
  it('connects a guest without a restored demo connection', () => {
    expect(needsDemoConnect(true, null)).toBe(true)
    expect(needsDemoConnect(true, restored([]))).toBe(true)
    expect(needsDemoConnect(true, restored([false]))).toBe(true)
  })

  it('does not connect again when a demo connection came back', () => {
    expect(needsDemoConnect(true, restored([false, true]))).toBe(false)
  })

  it('never connects anyone else', () => {
    expect(needsDemoConnect(false, null)).toBe(false)
    expect(needsDemoConnect(false, restored([true]))).toBe(false)
  })
})
