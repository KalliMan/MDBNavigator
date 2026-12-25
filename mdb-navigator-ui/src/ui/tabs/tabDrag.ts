// Where a dragged tab would land. Pure, so it is unit-tested without a browser.

// A place between tabs: gap 0 is before the first tab, gap n (the number of tabs) after the last one.
export interface TabGroup {
  // The first and the last gap a tab may be dropped in: pinned tabs stay among the pinned ones, the others after them.
  start: number;
  end: number;
}

export function groupOf(isPinned: boolean, pinnedCount: number, tabCount: number): TabGroup {
  return isPinned ? { start: 0, end: pinnedCount } : { start: pinnedCount, end: tabCount };
}

// The gap under the pointer, by the middles of the tabs from left to right, kept inside the tab's own group.
export function gapAt(middles: number[], x: number, group: TabGroup): number {
  const gap = middles.filter(middle => middle < x).length;
  return Math.min(Math.max(gap, group.start), group.end);
}

// The gaps on both sides of the tab itself leave it where it is.
export function movesTab(index: number, gap: number): boolean {
  return gap !== index && gap !== index + 1;
}
