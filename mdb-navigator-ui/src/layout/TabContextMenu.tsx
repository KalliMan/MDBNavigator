import Menus from '../ui/contextMenu/Menus';
import { CoordPosition } from '../types/coordPosition';
import { ArrangedTabs, CloseScope, tabsToClose } from './tabArrangement';

interface Props {
  // The tab the menu was opened on.
  tabId: string;
  label: string;
  // Rename and Duplicate are for query tabs only: a view is named after what it shows, and there is one of each.
  isQuery: boolean;
  tabs: ArrangedTabs;
  // Page coordinates, already clamped.
  position: CoordPosition;
  onClose: () => void;
  onTogglePin: () => void;
  onRename: () => void;
  onDuplicate: () => void;
  onMove: (gap: number) => void;
  onCloseTab: () => void;
  onCloseTabs: (ids: string[]) => void;
}

function Shortcut({ keys }: { keys: string }) {
  return <span className="ml-auto pl-8 text-xs opacity-70">{keys}</span>;
}

export default function TabContextMenu({
  tabId, label, isQuery, tabs, position, onClose, onTogglePin, onRename, onDuplicate, onMove, onCloseTab, onCloseTabs,
}: Props) {
  const index = tabs.ids.indexOf(tabId);
  const isPinned = index < tabs.pinnedCount;
  const isFirst = index === (isPinned ? 0 : tabs.pinnedCount);
  const isLast = index === (isPinned ? tabs.pinnedCount : tabs.ids.length) - 1;

  // Every item does its job and then closes the menu.
  const run = (action: () => void) => () => {
    action();
    onClose();
  };

  const closeItem = (scope: CloseScope, text: string) => {
    const ids = tabsToClose(tabs, tabId, scope);
    return <Menus.MenuItem disabled={ids.length === 0} onClick={run(() => onCloseTabs(ids))}>{text}</Menus.MenuItem>;
  };

  return (
    <Menus id="tabContextMenu" label={`${label} tab actions`} targetPosition={position} clickedOutside={onClose}>
      <Menus.MenuItem onClick={run(onTogglePin)}>{isPinned ? 'Unpin' : 'Pin'}</Menus.MenuItem>
      {isQuery && <Menus.MenuItem onClick={run(onRename)}>Rename…<Shortcut keys="F2" /></Menus.MenuItem>}
      {isQuery && <Menus.MenuItem onClick={run(onDuplicate)}>Duplicate</Menus.MenuItem>}
      <Menus.MenuItemSeparator />
      <Menus.MenuItem disabled={isFirst} onClick={run(() => onMove(index - 1))}>Move left<Shortcut keys="Ctrl+Shift+←" /></Menus.MenuItem>
      <Menus.MenuItem disabled={isLast} onClick={run(() => onMove(index + 2))}>Move right<Shortcut keys="Ctrl+Shift+→" /></Menus.MenuItem>
      <Menus.MenuItemSeparator />
      <Menus.MenuItem onClick={run(onCloseTab)}>Close{!isPinned && <Shortcut keys="Delete" />}</Menus.MenuItem>
      {closeItem('others', 'Close others')}
      {closeItem('right', 'Close to the right')}
      {closeItem('all', 'Close all')}
    </Menus>
  );
}
