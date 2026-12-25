import { Children, isValidElement, ReactElement, useEffect, useRef, useState } from 'react';
import Tab, { TabProps } from './Tab';
import { LuChevronLeft, LuChevronRight, LuPin, LuPlus, LuX } from 'react-icons/lu';
import { CoordPosition } from '../../types/coordPosition';
import { gapAt, groupOf, movesTab } from './tabDrag';

type TabElement = ReactElement<React.PropsWithChildren<TabProps>>;

interface Props {
  // Controlled: the parent owns which tab is active.
  activeId: string | null;
  onClose?: (id: string) => void;
  onSetActiveTab?: (id: string) => void;
  // gap: the place between tabs where the tab was dropped (see tabDrag.ts).
  onMove?: (id: string, gap: number) => void;
  onUnpin?: (id: string) => void;
  // Double-click or F2.
  onRename?: (id: string) => void;
  // Right-click, the menu key or Shift+F10. Page coordinates.
  onOpenMenu?: (id: string, position: CoordPosition) => void;
  // The + button after the last tab.
  newTab?: { title: string; disabled: boolean; onClick: () => void };
}

// The pointer must move this far before a press on a tab becomes a drag, so a click with a shaky hand stays a click.
const DRAG_THRESHOLD = 5;
// While a tab is dragged this close to an end of the strip, the strip scrolls that way, by this much per frame.
const SCROLL_EDGE = 32;
const SCROLL_STEP = 8;

interface Drag {
  id: string;
  pointerId: number;
  startX: number;
  x: number;
  started: boolean;
}

export default function Tabs({ activeId, onClose, onSetActiveTab, onMove, onUnpin, onRename, onOpenMenu, newTab, children }: React.PropsWithChildren<Props>) {

  // Children are <Tabs.Tab> elements; their props (id, label, content) describe the tabs.
  const childrenProps = Children.toArray(children).filter(isValidElement) as TabElement[];
  const scrollContainerRef = useRef<HTMLDivElement | null>(null);
  const [overflowing, setOverflowing] = useState(false);
  const pinnedCount = childrenProps.filter(child => child.props.pinned).length;

  // The press that may become a drag, or is one. A ref: it changes with every pointer move, which must not re-render.
  const drag = useRef<Drag | null>(null);
  // What the strip shows of the drag: the tab in the hand, and the gap it would land in (null: it would not move).
  const [dragView, setDragView] = useState<{ id: string; gap: number | null } | null>(null);
  // The browser may send a click after a drag's release; that one must not activate a tab.
  const ignoreClick = useRef(false);

  // Changes when a tab is added, closed or renamed, so the effect below measures again.
  const tabsKey = JSON.stringify(childrenProps.map(child => [child.props.id, child.props.label, child.props.sublabel]));

  // The scroll arrows show only while the tabs don't fit. The observer also reports once when it starts observing,
  // so this effect sets no state itself. The strip is as wide as its tabs, often a fraction of a pixel, and the two
  // widths are rounded each in its own way: hence the one pixel. Showing the arrows makes the strip 48 px narrower, so tabs that needed
  // them still do; hiding them only happens when the tabs fit the narrower strip, so the state can't flip back
  // and forth.
  useEffect(() => {
    const container = scrollContainerRef.current;
    if (!container) return;

    const observer = new ResizeObserver(() => {
      setOverflowing(container.scrollWidth > container.clientWidth + 1);
    });
    observer.observe(container);
    return () => observer.disconnect();
  }, [tabsKey]);

  useEffect(() => {
    if (!activeId || !scrollContainerRef.current) return;

    const activeElement = scrollContainerRef.current.querySelector(
      `[data-tab-id="${activeId}"]`
    );

    activeElement?.scrollIntoView({ behavior: 'smooth', block: 'nearest', inline: 'nearest' });
  }, [activeId]);

  // Set by the Delete key only. After the parent closes the tab and picks a new active one, the effect below moves the
  // focus onto that tab's button, so a keyboard user isn't left on <body>. A mouse close or a programmatic change of
  // the active tab never sets it, so those never move the focus.
  const focusActiveAfterDelete = useRef(false);

  useEffect(() => {
    if (!focusActiveAfterDelete.current) return;
    focusActiveAfterDelete.current = false;
    if (!activeId) return; // no tab left
    // getElementById, not a selector: tab ids can contain characters like ':' (activity:<guid>).
    document.getElementById(`tab-${activeId}`)?.focus();
  }, [activeId]);

  const handleClick = (e: React.MouseEvent<HTMLButtonElement, MouseEvent>, newActiveTab: string) => {
    e.preventDefault();
    // A mouse click is not the Delete key: drop a flag the parent left behind by not closing the tab.
    focusActiveAfterDelete.current = false;
    if (ignoreClick.current) return;
    onSetActiveTab?.(newActiveTab);
  };

  // The focus goes to the tab first, so that it comes back there when the menu closes, whatever was clicked.
  function openMenu(id: string, position: CoordPosition) {
    document.getElementById(`tab-${id}`)?.focus({ preventScroll: true });
    onOpenMenu?.(id, position);
  }

  // A tab moved with the keyboard may have left the visible part of the strip.
  const revealTab = useRef<string | null>(null);
  useEffect(() => {
    if (!revealTab.current) return;
    document.getElementById(`tab-${revealTab.current}`)?.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    revealTab.current = null;
  });

  // Dragging uses pointer events and not the browser's own drag and drop, whose ghost image and "not allowed" cursor
  // can't be styled and which would let a tab's text be dropped into the editor.
  function handlePointerDown(e: React.PointerEvent<HTMLDivElement>) {
    ignoreClick.current = false;
    // Not for touch: there a swipe scrolls the strip (the menu has Move left and Move right).
    if (!onMove || e.button !== 0 || e.pointerType === 'touch' || !(e.target instanceof Element)) return;
    if (e.target.closest('[data-tab-button]')) return; // close, unpin
    const id = e.target.closest('[data-tab-id]')?.getAttribute('data-tab-id');
    if (id) {
      drag.current = { id, pointerId: e.pointerId, startX: e.clientX, x: e.clientX, started: false };
    }
  }

  function handlePointerMove(e: React.PointerEvent<HTMLDivElement>) {
    const current = drag.current;
    if (!current || current.pointerId !== e.pointerId) return;
    if ((e.buttons & 1) === 0) {
      // Released outside the strip before it became a drag.
      endDrag(false);
      return;
    }
    current.x = e.clientX;
    if (!current.started && Math.abs(e.clientX - current.startX) >= DRAG_THRESHOLD) {
      current.started = true;
      // Captured only now: capturing on the press would take the click away from the tab.
      e.currentTarget.setPointerCapture(e.pointerId);
      setDragView({ id: current.id, gap: null });
    }
  }

  function endDrag(drop: boolean) {
    const current = drag.current;
    drag.current = null;
    if (!current?.started) return;
    ignoreClick.current = true;
    if (drop && dragView && dragView.gap !== null) {
      onMove?.(current.id, dragView.gap);
    }
    setDragView(null);
  }

  const draggedId = dragView?.id ?? null;
  const draggedIndex = childrenProps.findIndex(child => child.props.id === draggedId);
  const tabCount = childrenProps.length;

  // While dragging, every frame looks where the pointer is: the strip scrolls under a pointer that holds still.
  useEffect(() => {
    const container = scrollContainerRef.current;
    if (draggedId === null || draggedIndex === -1 || !container) return;

    const group = groupOf(draggedIndex < pinnedCount, pinnedCount, tabCount);
    let frame = requestAnimationFrame(function look() {
      frame = requestAnimationFrame(look);
      const x = drag.current?.x;
      if (x === undefined) return;
      const strip = container.getBoundingClientRect();
      if (x < strip.left + SCROLL_EDGE) container.scrollLeft -= SCROLL_STEP;
      else if (x > strip.right - SCROLL_EDGE) container.scrollLeft += SCROLL_STEP;

      const middles = Array.from(container.querySelectorAll('[data-tab-id]'), tab => {
        const rect = tab.getBoundingClientRect();
        return rect.left + rect.width / 2;
      });
      const gap = gapAt(middles, x, group);
      const next = movesTab(draggedIndex, gap) ? gap : null;
      setDragView(view => (view && view.gap !== next ? { ...view, gap: next } : view));
    });

    const cancelOnEscape = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return;
      e.preventDefault();
      drag.current = null;
      ignoreClick.current = true;
      setDragView(null);
    };
    document.addEventListener('keydown', cancelOnEscape);
    document.body.classList.add('is-dragging-tab');
    return () => {
      cancelAnimationFrame(frame);
      document.removeEventListener('keydown', cancelOnEscape);
      document.body.classList.remove('is-dragging-tab');
    };
  }, [draggedId, draggedIndex, pinnedCount, tabCount]);

  // Arrow keys, Home and End move between tabs (the tab list's roving tabindex: only the active tab is in the Tab
  // order); Delete closes the tab, as the close button's tooltip says.
  const handleKeyDown = (e: React.KeyboardEvent<HTMLButtonElement>, id: string) => {
    const ids = childrenProps.map(child => child.props.id);
    const index = ids.indexOf(id);
    const isPinned = index < pinnedCount;

    if (e.key === 'ContextMenu' || (e.shiftKey && e.key === 'F10')) {
      e.preventDefault();
      const rect = e.currentTarget.getBoundingClientRect();
      openMenu(id, { x: rect.left + window.scrollX, y: rect.bottom + window.scrollY });
      return;
    }
    // Ctrl+Shift+Arrow moves the tab itself. (Browsers keep Ctrl+Shift+PageUp and PageDown for their own tabs.)
    if ((e.ctrlKey || e.metaKey) && e.shiftKey && (e.key === 'ArrowLeft' || e.key === 'ArrowRight')) {
      e.preventDefault();
      const gap = e.key === 'ArrowLeft' ? index - 1 : index + 2;
      const group = groupOf(isPinned, pinnedCount, ids.length);
      if (gap >= group.start && gap <= group.end) {
        revealTab.current = id;
        onMove?.(id, gap);
      }
      return;
    }

    let target: string | undefined;
    switch (e.key) {
      case 'ArrowRight': target = ids[(index + 1) % ids.length]; break;
      case 'ArrowLeft': target = ids[(index - 1 + ids.length) % ids.length]; break;
      case 'Home': target = ids[0]; break;
      case 'End': target = ids[ids.length - 1]; break;
      case 'Delete':
        e.preventDefault();
        // A pinned tab is protected from a slip of the hand; its menu still has Close.
        if (isPinned) return;
        // Only closing the active tab changes activeId, which is what triggers the effect that moves the focus.
        focusActiveAfterDelete.current = id === activeId;
        onClose?.(id);
        return;
      case 'F2':
        e.preventDefault();
        onRename?.(id);
        return;
      default: return;
    }
    e.preventDefault();
    onSetActiveTab?.(target);
    // All tab buttons are rendered, so the target exists already.
    document.getElementById(`tab-${target}`)?.focus();
  };

  if (!children) {
    return null;
  }

  const scrollTabs = (direction: 'left' | 'right') => {
    const container = scrollContainerRef.current;
    if (!container) return;

    const scrollAmount = 150;
    container.scrollBy({
      left: direction === 'left' ? -scrollAmount : scrollAmount,
      behavior: 'smooth',
    });
  };

  return (
    // Fills exactly the parent's height (no h-screen: that overflowed the app frame and caused a second scrollbar).
    <div className="h-full flex flex-col">
      <div className="flex h-10 w-full flex-none items-stretch border-b border-line bg-chrome">
        {overflowing && (
          <button
            type="button"
            aria-label="Scroll tabs left"
            className="flex w-6 flex-none items-center justify-center text-fg-muted hover:text-fg cursor-pointer"
            onClick={() => scrollTabs('left')}
          >
            <LuChevronLeft size={14} aria-hidden="true" />
          </button>
        )}
        <div
          ref={scrollContainerRef}
          role="tablist"
          aria-label="Open tabs"
          // As wide as its tabs, so that the + button stands right after the last one, and narrower when they don't fit.
          className="flex min-w-0 flex-initial overflow-x-auto scrollbar-thin"
          onPointerDown={handlePointerDown}
          onPointerMove={handlePointerMove}
          onPointerUp={() => endDrag(true)}
          onPointerCancel={() => endDrag(false)}
          onLostPointerCapture={() => endDrag(false)}
        >
          {childrenProps.map((child, index) => {
            const isActive = activeId === child.props.id;
            const isPinned = !!child.props.pinned;
            // The line that shows where the dragged tab would land; after the last tab it is on that tab's right.
            const dropLine = dragView?.gap === index ? 'left-0'
              : dragView?.gap === tabCount && index === tabCount - 1 ? 'right-0' : null;
            return (
              <div
                key={child.props.id}
                data-tab-id={child.props.id}
                role="presentation"
                className={`relative flex flex-none items-stretch border-r border-line ${isActive ? 'bg-canvas' : 'hover:bg-hover'} ${draggedId === child.props.id ? 'opacity-50' : ''}`}
                style={child.props.color ? { boxShadow: `inset 0 3px 0 ${child.props.color}` } : undefined}
                onContextMenu={e => {
                  e.preventDefault();
                  openMenu(child.props.id, { x: e.pageX, y: e.pageY });
                }}
                // The middle button closes, as in browsers. Without preventDefault on the press, Windows starts scrolling.
                onMouseDown={e => {
                  if (e.button === 1) e.preventDefault();
                }}
                onAuxClick={e => {
                  if (e.button === 1 && !isPinned) onClose?.(child.props.id);
                }}
              >
                {dropLine && <span aria-hidden="true" className={`absolute inset-y-0 z-10 w-0.5 bg-accent ${dropLine}`} />}
                <button
                  type="button"
                  role="tab"
                  id={`tab-${child.props.id}`}
                  aria-selected={isActive}
                  aria-controls={`panel-${child.props.id}`}
                  aria-haspopup={onOpenMenu ? 'menu' : undefined}
                  tabIndex={isActive ? 0 : -1}
                  title={child.props.title}
                  className="flex flex-col justify-center gap-px pl-3 pr-1 text-left cursor-pointer"
                  onClick={e => handleClick(e, child.props.id)}
                  onDoubleClick={() => onRename?.(child.props.id)}
                  onKeyDown={e => handleKeyDown(e, child.props.id)}
                >
                  <span className={`leading-4 ${isActive ? 'font-medium text-fg' : 'text-fg-muted'}`}>
                    {child.props.label}
                    {isPinned && <span className="sr-only">, pinned</span>}
                  </span>
                  {child.props.sublabel && (
                    <span className="text-xs leading-4 text-fg-muted">{child.props.sublabel}</span>
                  )}
                </button>
                <button
                  type="button"
                  // Keyboard users close a tab with Delete on the tab itself, so this button stays out of the Tab
                  // order and the accessibility tree; it is for the mouse.
                  tabIndex={-1}
                  aria-hidden="true"
                  data-tab-button
                  title={isPinned ? 'Unpin' : 'Close (Delete)'}
                  aria-label={`${isPinned ? 'Unpin' : 'Close'} ${child.props.label}`}
                  className="mr-1 flex size-6 self-center items-center justify-center rounded-[3px] text-fg-muted hover:bg-hover hover:text-fg cursor-pointer"
                  onClick={() => (isPinned ? onUnpin : onClose)?.(child.props.id)}
                >
                  {isPinned ? <LuPin size={12} aria-hidden="true" /> : <LuX size={12} aria-hidden="true" />}
                </button>
              </div>
            );
          })}
        </div>
        {overflowing && (
          <button
            type="button"
            aria-label="Scroll tabs right"
            className="flex w-6 flex-none items-center justify-center text-fg-muted hover:text-fg cursor-pointer"
            onClick={() => scrollTabs('right')}
          >
            <LuChevronRight size={14} aria-hidden="true" />
          </button>
        )}
        {newTab && (
          // The span carries the tooltip: a disabled button shows none in some browsers.
          <span className="flex flex-none items-center px-1" title={newTab.title}>
            <button
              type="button"
              aria-label="New query"
              disabled={newTab.disabled}
              onClick={newTab.onClick}
              className="flex size-6 items-center justify-center rounded-[3px] text-fg-muted hover:bg-hover hover:text-fg disabled:cursor-not-allowed disabled:text-fg-faint disabled:hover:bg-transparent cursor-pointer"
            >
              <LuPlus size={14} aria-hidden="true" />
            </button>
          </span>
        )}
      </div>
      <div className="flex-1 min-h-0">
        {/* All tabs stay mounted (inactive ones hidden), so editor text, results and scroll survive tab switches. */}
        {/* Sorted by id, not as the strip: a panel that moves in the document loses its scroll position. */}
        {[...childrenProps].sort((a, b) => (a.props.id < b.props.id ? -1 : 1)).map((child) => (
          <div
            role="tabpanel"
            id={`panel-${child.props.id}`}
            aria-labelledby={`tab-${child.props.id}`}
            className={child.props.id === activeId ? 'h-full' : 'hidden'}
            key={child.props.id}
          >
            {child.props.children}
          </div>
        ))}
      </div>
    </div>
  );
}

Tabs.Tab = Tab;
