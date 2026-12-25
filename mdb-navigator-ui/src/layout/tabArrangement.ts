// The order of the workspace tabs and which of them are pinned. Pure, so it is unit-tested; MainBar keeps the state.

// What the user arranged. A tab that isn't in `order` yet stands after the others, in the order it was opened, so
// opening and closing tabs needs no bookkeeping here. Ids of closed tabs may stay in it: they count for nothing.
export interface TabArrangement {
  order: readonly string[];
  pinned: readonly string[];
}

export const NO_ARRANGEMENT: TabArrangement = { order: [], pinned: [] };

// The strip as it is shown: the pinned tabs first.
export interface ArrangedTabs {
  ids: string[];
  pinnedCount: number;
}

export const TAB_TITLE_MAX_LENGTH = 60;

// TabContextMenu is rendered in a portal and nothing keeps it inside the window, so MainBar clamps its position with
// this size. Raise the height when an item is added.
export const TAB_MENU_SIZE = { width: 250, height: 290 };

export type CloseScope = 'others' | 'right' | 'all';

// openIds: the open tabs, in the order they were opened.
export function arrangeTabs(openIds: string[], { order, pinned }: TabArrangement): ArrangedTabs {
  const open = new Set(openIds);
  const known = order.filter(id => open.has(id));
  const placed = new Set(known);
  const all = [...known, ...openIds.filter(id => !placed.has(id))];
  const isPinned = new Set(pinned);
  const first = all.filter(id => isPinned.has(id));
  return { ids: [...first, ...all.filter(id => !isPinned.has(id))], pinnedCount: first.length };
}

function pinnedIds(tabs: ArrangedTabs): string[] {
  return tabs.ids.slice(0, tabs.pinnedCount);
}

// A newly pinned tab goes after the other pinned ones, an unpinned one becomes the first of the rest: in both cases it
// moves no further than it has to.
export function togglePin(tabs: ArrangedTabs, id: string): TabArrangement {
  const pinned = pinnedIds(tabs);
  return { order: tabs.ids, pinned: pinned.includes(id) ? pinned.filter(p => p !== id) : [...pinned, id] };
}

// gap: the place between tabs, counted before the tab is taken out (see ui/tabs/tabDrag.ts).
export function moveTab(tabs: ArrangedTabs, id: string, gap: number): TabArrangement {
  const index = tabs.ids.indexOf(id);
  const rest = tabs.ids.filter(other => other !== id);
  if (index !== -1) {
    rest.splice(gap > index ? gap - 1 : gap, 0, id);
  }
  return { order: rest, pinned: pinnedIds(tabs) };
}

// A copy stands right after its original (after the pinned tabs, when the original is pinned: the copy isn't).
export function placeAfter(tabs: ArrangedTabs, id: string, newId: string): TabArrangement {
  const order = [...tabs.ids];
  order.splice(order.indexOf(id) + 1, 0, newId);
  return { order, pinned: pinnedIds(tabs) };
}

// The tabs that Close others, Close to the right and Close all close. Never a pinned one.
export function tabsToClose(tabs: ArrangedTabs, id: string, scope: CloseScope): string[] {
  const index = tabs.ids.indexOf(id);
  return tabs.ids.filter((other, i) =>
    i >= tabs.pinnedCount && (scope === 'all' || (scope === 'others' ? other !== id : i > index)));
}

// The active tab after closing some: the same one while it stays, else the tab the menu was opened on, else the
// nearest one to its left that stays, else the first that stays.
export function activeAfterClose(ids: string[], closing: string[], activeId: string | null, menuTabId?: string): string | null {
  const stays = (id: string) => !closing.includes(id);
  if (activeId !== null && stays(activeId)) {
    return activeId;
  }
  if (menuTabId !== undefined && stays(menuTabId)) {
    return menuTabId;
  }
  const index = activeId === null ? 0 : ids.indexOf(activeId);
  return ids.slice(0, Math.max(0, index)).reverse().find(stays) ?? ids.find(stays) ?? null;
}

// "public.film" becomes "public.film (2)", and a copy of that "public.film (3)".
export function copyTitle(title: string, openTitles: string[]): string {
  const base = title.replace(/ \(\d+\)$/, '');
  let n = 2;
  while (openTitles.includes(`${base} (${n})`)) {
    n += 1;
  }
  return `${base} (${n})`;
}

// Asked before a menu item closes tabs with changes. changed: the titles of those tabs.
export function closeTabsQuestion(closingCount: number, changed: string[]): string {
  const what = closingCount === 1 ? 'Close this tab?' : `Close ${closingCount} tabs?`;
  return changed.length === 1
    ? `${what} The changes in "${changed[0]}" will be lost.`
    : `${what} The changes in ${changed.length} of them will be lost.`;
}
