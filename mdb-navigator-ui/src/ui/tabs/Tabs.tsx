import { Children, isValidElement, ReactElement, useEffect, useRef, useState } from 'react';
import Tab, { TabProps } from './Tab';
import { LuChevronLeft, LuChevronRight, LuX } from 'react-icons/lu';

type TabElement = ReactElement<React.PropsWithChildren<TabProps>>;

interface Props {
  // Controlled: the parent owns which tab is active.
  activeId: string | null;
  onClose?: (id: string) => void;
  onSetActiveTab?: (id: string) => void;
}

export default function Tabs({ activeId, onClose, onSetActiveTab, children }: React.PropsWithChildren<Props>) {

  // Children are <Tabs.Tab> elements; their props (id, label, content) describe the tabs.
  const childrenProps = Children.toArray(children).filter(isValidElement) as TabElement[];
  const scrollContainerRef = useRef<HTMLDivElement | null>(null);
  const [overflowing, setOverflowing] = useState(false);

  // Changes when a tab is added, closed or renamed, so the effect below measures again.
  const tabsKey = JSON.stringify(childrenProps.map(child => [child.props.id, child.props.label, child.props.sublabel]));

  // The scroll arrows show only while the tabs don't fit. The observer also reports once when it starts observing,
  // so this effect sets no state itself. Showing the arrows makes the strip 48 px narrower, so tabs that needed
  // them still do; hiding them only happens when the tabs fit the narrower strip, so the state can't flip back
  // and forth.
  useEffect(() => {
    const container = scrollContainerRef.current;
    if (!container) return;

    const observer = new ResizeObserver(() => {
      setOverflowing(container.scrollWidth > container.clientWidth);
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
    onSetActiveTab?.(newActiveTab);
  };

  // Arrow keys, Home and End move between tabs (the tab list's roving tabindex: only the active tab is in the Tab
  // order); Delete closes the tab, as the close button's tooltip says.
  const handleKeyDown = (e: React.KeyboardEvent<HTMLButtonElement>, id: string) => {
    const ids = childrenProps.map(child => child.props.id);
    const index = ids.indexOf(id);
    let target: string | undefined;
    switch (e.key) {
      case 'ArrowRight': target = ids[(index + 1) % ids.length]; break;
      case 'ArrowLeft': target = ids[(index - 1 + ids.length) % ids.length]; break;
      case 'Home': target = ids[0]; break;
      case 'End': target = ids[ids.length - 1]; break;
      case 'Delete':
        e.preventDefault();
        // Only closing the active tab changes activeId, which is what triggers the effect that moves the focus.
        focusActiveAfterDelete.current = id === activeId;
        onClose?.(id);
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
          className="flex flex-1 overflow-x-auto scrollbar-thin"
        >
          {childrenProps.map(child => {
            const isActive = activeId === child.props.id;
            return (
              <div
                key={child.props.id}
                data-tab-id={child.props.id}
                className={`flex flex-none items-stretch border-r border-line ${isActive ? 'bg-canvas' : 'hover:bg-hover'}`}
                style={child.props.color ? { boxShadow: `inset 0 3px 0 ${child.props.color}` } : undefined}
              >
                <button
                  type="button"
                  role="tab"
                  id={`tab-${child.props.id}`}
                  aria-selected={isActive}
                  aria-controls={`panel-${child.props.id}`}
                  tabIndex={isActive ? 0 : -1}
                  title={child.props.title}
                  className="flex flex-col justify-center gap-px pl-3 pr-1 text-left cursor-pointer"
                  onClick={e => handleClick(e, child.props.id)}
                  onKeyDown={e => handleKeyDown(e, child.props.id)}
                >
                  <span className={`leading-4 ${isActive ? 'font-medium text-fg' : 'text-fg-muted'}`}>{child.props.label}</span>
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
                  title="Close (Delete)"
                  aria-label={`Close ${child.props.label}`}
                  className="mr-1 flex size-6 self-center items-center justify-center rounded-[3px] text-fg-muted hover:bg-hover hover:text-fg cursor-pointer"
                  onClick={() => onClose?.(child.props.id)}
                >
                  <LuX size={12} aria-hidden="true" />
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
      </div>
      <div className="flex-1 min-h-0">
        {/* All tabs stay mounted (inactive ones hidden), so editor text, results and scroll survive tab switches. */}
        {childrenProps.map((child) => (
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
