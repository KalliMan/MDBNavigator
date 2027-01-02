import Menus from "../contextMenu/Menus";
import { CoordPosition } from "../../types/coordPosition";

interface Props {
  // Page coordinates, already clamped.
  position: CoordPosition;
  onClose: () => void;
  onCopy: () => void;
  onCopyWithHeaders: () => void;
  onViewCell: () => void;
  onViewRecord: () => void;
  onSelectAll: () => void;
  // The column of the active cell, which "Color rows by" takes.
  columnName: string;
  // True when that column colors the rows already: the item then stops it.
  colored: boolean;
  // False while rows are still arriving.
  canColor: boolean;
  onToggleColors: () => void;
}

function Shortcut({ keys }: { keys: string }) {
  return <span className="ml-auto pl-8 text-xs opacity-70">{keys}</span>;
}

export default function GridContextMenu({
  position, onClose, onCopy, onCopyWithHeaders, onViewCell, onViewRecord, onSelectAll, columnName, colored, canColor,
  onToggleColors,
}: Props) {
  // Every item does its job and then closes the menu.
  const run = (action: () => void) => () => {
    action();
    onClose();
  };

  return (
    <Menus id="gridContextMenu" label="Cell actions" targetPosition={position} clickedOutside={onClose}>
      <Menus.MenuItem onClick={run(onCopy)}>
        Copy<Shortcut keys="Ctrl+C" />
      </Menus.MenuItem>
      <Menus.MenuItem onClick={run(onCopyWithHeaders)}>
        Copy with headers<Shortcut keys="Ctrl+Shift+C" />
      </Menus.MenuItem>
      <Menus.MenuItemSeparator />
      <Menus.MenuItem onClick={run(onViewCell)}>
        View cell value<Shortcut keys="Enter" />
      </Menus.MenuItem>
      <Menus.MenuItem onClick={run(onViewRecord)}>
        View record<Shortcut keys="Shift+Enter" />
      </Menus.MenuItem>
      <Menus.MenuItemSeparator />
      <Menus.MenuItem disabled={!canColor} onClick={run(onToggleColors)}>
        {colored ? 'Stop coloring rows' : <span className="max-w-60 truncate">Color rows by {columnName}</span>}
      </Menus.MenuItem>
      <Menus.MenuItemSeparator />
      <Menus.MenuItem onClick={run(onSelectAll)}>
        Select all<Shortcut keys="Ctrl+A" />
      </Menus.MenuItem>
    </Menus>
  );
}
