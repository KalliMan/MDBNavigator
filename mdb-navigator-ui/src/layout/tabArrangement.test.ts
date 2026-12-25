import { describe, expect, it } from 'vitest'
import {
  activeAfterClose, arrangeTabs, closeTabsQuestion, copyTitle, moveTab, NO_ARRANGEMENT, placeAfter, tabsToClose, togglePin,
} from './tabArrangement'

const open = ['a', 'b', 'c', 'd']

describe('arrangeTabs', () => {
  it('keeps the order of opening until something is arranged', () => {
    expect(arrangeTabs(open, NO_ARRANGEMENT)).toEqual({ ids: open, pinnedCount: 0 })
  })
  it('puts new tabs at the end and forgets closed ones', () => {
    expect(arrangeTabs(['a', 'c', 'e'], { order: ['c', 'b', 'a'], pinned: ['b'] })).toEqual({ ids: ['c', 'a', 'e'], pinnedCount: 0 })
  })
})

describe('togglePin', () => {
  it('adds a pinned tab after the other pinned ones', () => {
    const one = togglePin(arrangeTabs(open, NO_ARRANGEMENT), 'c')
    const two = togglePin(arrangeTabs(open, one), 'a')
    expect(arrangeTabs(open, two)).toEqual({ ids: ['c', 'a', 'b', 'd'], pinnedCount: 2 })
  })
  it('puts an unpinned tab first among the rest', () => {
    const pinned = arrangeTabs(open, { order: open, pinned: ['a', 'b'] })
    expect(arrangeTabs(open, togglePin(pinned, 'a'))).toEqual({ ids: ['b', 'a', 'c', 'd'], pinnedCount: 1 })
  })
})

describe('moveTab', () => {
  const tabs = arrangeTabs(open, NO_ARRANGEMENT)
  it('counts the gap before the tab is taken out', () => {
    expect(moveTab(tabs, 'a', 3).order).toEqual(['b', 'c', 'a', 'd'])
    expect(moveTab(tabs, 'd', 0).order).toEqual(['d', 'a', 'b', 'c'])
  })
  it('leaves the tab where it is for the gaps on its two sides', () => {
    expect(moveTab(tabs, 'b', 1).order).toEqual(open)
    expect(moveTab(tabs, 'b', 2).order).toEqual(open)
  })
  it('ignores a tab that is gone', () => {
    expect(moveTab(tabs, 'x', 1).order).toEqual(open)
  })
})

describe('placeAfter', () => {
  it('puts the copy next to its original', () => {
    expect(arrangeTabs([...open, 'e'], placeAfter(arrangeTabs(open, NO_ARRANGEMENT), 'b', 'e')).ids).toEqual(['a', 'b', 'e', 'c', 'd'])
  })
  it('does not pin the copy of a pinned tab', () => {
    const tabs = arrangeTabs(open, { order: open, pinned: ['a', 'b'] })
    expect(arrangeTabs([...open, 'e'], placeAfter(tabs, 'a', 'e'))).toEqual({ ids: ['a', 'b', 'e', 'c', 'd'], pinnedCount: 2 })
  })
})

describe('tabsToClose', () => {
  const tabs = arrangeTabs(open, { order: open, pinned: ['a'] })
  it('never names a pinned tab', () => {
    expect(tabsToClose(tabs, 'c', 'others')).toEqual(['b', 'd'])
    expect(tabsToClose(tabs, 'c', 'all')).toEqual(['b', 'c', 'd'])
    expect(tabsToClose(tabs, 'a', 'right')).toEqual(['b', 'c', 'd'])
  })
  it('is empty with nothing to the right', () => {
    expect(tabsToClose(tabs, 'd', 'right')).toEqual([])
  })
})

describe('activeAfterClose', () => {
  it('keeps the active tab while it stays', () => {
    expect(activeAfterClose(open, ['a'], 'c')).toBe('c')
  })
  it('takes the tab of the menu, then the left neighbour, then the first', () => {
    expect(activeAfterClose(open, ['a', 'b', 'd'], 'a', 'c')).toBe('c')
    expect(activeAfterClose(open, ['b', 'c'], 'c')).toBe('a')
    expect(activeAfterClose(open, ['a'], 'a')).toBe('b')
    expect(activeAfterClose(open, open, 'b', 'b')).toBeNull()
  })
})

describe('copyTitle', () => {
  it('numbers copies, and copies of copies', () => {
    expect(copyTitle('public.film', ['public.film'])).toBe('public.film (2)')
    expect(copyTitle('public.film (2)', ['public.film', 'public.film (2)'])).toBe('public.film (3)')
  })
})

describe('closeTabsQuestion', () => {
  it('names one changed tab and counts several', () => {
    expect(closeTabsQuestion(1, ['public.actor'])).toBe('Close this tab? The changes in "public.actor" will be lost.')
    expect(closeTabsQuestion(5, ['a', 'b'])).toBe('Close 5 tabs? The changes in 2 of them will be lost.')
  })
})
