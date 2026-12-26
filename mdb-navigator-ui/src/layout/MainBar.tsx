import { useCallback, useEffect, useRef, useState } from 'react';
import Tabs from '../ui/tabs/Tabs';

import { v4 as uuidv4 } from 'uuid';
import DatabaseCommandAndResult from '../features/databaseCommand/DatabaseCommandAndResult';
import NoQueryOpen from '../features/databaseCommand/NoQueryOpen';
import { DatabaseSQLCommandQuery } from '../models/databaseCommand/query/databaseSQLCommandQuery';
import useCommandQueryContext from '../contexts/commandQuery/useCommandQueryContext';
import useDatabaseCommandContext from '../contexts/databaseCommand/useDatabaseCommandContext';
import useDatabaseServerConnectContext from '../contexts/databaseServerConnect/useDatabaseServerConnect';
import useWorkspaceViews from '../contexts/workspaceViews/useWorkspaceViews';
import { WorkspaceView } from '../contexts/workspaceViews/WorkspaceViewsContext';
import { QueryTarget } from '../models/databaseCommand/query/queryTarget';
import { newTabTarget, noQueryTargetText, queryTargetFor } from '../features/databaseCommand/queryTargets';
import DiscardChangesConfirm from './DiscardChangesConfirm';
import RenameTabDialog from './RenameTabDialog';
import TabContextMenu from './TabContextMenu';
import {
  activeAfterClose, arrangeTabs, closeTabsQuestion, copyTitle, moveTab, NO_ARRANGEMENT, placeAfter, TAB_MENU_SIZE,
  TabArrangement, togglePin,
} from './tabArrangement';
import { clampMenuPosition } from '../ui/dataGrid/gridGeometry';
import { CoordPosition } from '../types/coordPosition';
import useDatabaseSchemaContext from '../contexts/databaseSchema/useDatabaseSchema';
import { dialectOf } from '../features/connect/connectionFeatures';
import { hasSchemas } from '../models/connect/sqlDialect';
import useWorkspaceStore from '../contexts/workspaceStore/useWorkspaceStore';
import { toast } from 'react-toastify';
import { lostTextsWarning, restoredTabs } from '../features/workspace/restoredTabs';
import { toStoredWorkspace } from '../features/workspace/storedWorkspace';

interface TabData {
  id: string;
  title: string;
  target: QueryTarget;
  // Where the tab stands in the strip, among query tabs and views, until the user moves it.
  openedAt: number;
  // The text the tab started with: closing several tabs asks first when the editor's text differs from it.
  startText: string;
  // Edited before a reload (1.13): the restored text is the start text, so the difference alone wouldn't say so.
  restoredEdited: boolean;

  databaseCommandQuery: DatabaseSQLCommandQuery;
}

// How long after a change the workspace is stored (1.13). Typing waits longer: a text is big, and pauses come often.
const SAVE_AFTER_CHANGE_MS = 300;
const SAVE_AFTER_TYPING_MS = 1000;

// One strip for query tabs and views (a diagram, a server's activity), in the order they were opened until the user moves them.
type StripTab =
  | { kind: 'query'; id: string; openedAt: number; tab: TabData }
  | { kind: 'view'; id: string; openedAt: number; view: WorkspaceView };

function Mainbar() {
  const { databaseCommandQueries, lastTreeDatabase, queryForDatabase } = useCommandQueryContext();
  const { commands, removeDatabaseSQLCommand } = useDatabaseCommandContext();
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { databaseSchemas } = useDatabaseSchemaContext();
  const { views, lastOpened, closeWorkspaceView, dirtyKeys } = useWorkspaceViews();

  // What was open before a reload (1.13).
  const { restored, save } = useWorkspaceStore();

  const [tabsData, setTabsData] = useState<TabData[]>(() => restoredTabs(restored));
  // Single source of truth for the active tab (Tabs is controlled).
  const [activeTabId, setActiveTabId] = useState<string | null>(restored?.activeId ?? null);
  const processedQueryIds = useRef<Set<string>>(new Set());
  // Keeps tab numbers unique even after tabs are closed.
  const tabCounter = useRef(restored?.tabCounter ?? 0);
  // Which tabs are pinned, and the order the user gave them.
  const [arrangement, setArrangement] = useState<TabArrangement>(
    () => (restored ? { order: restored.order, pinned: restored.pinned } : NO_ARRANGEMENT));
  const [menu, setMenu] = useState<{ tabId: string; position: CoordPosition } | null>(null);
  const [renamingId, setRenamingId] = useState<string | null>(null);
  // The tabs the user asked to close while some have changes that closing would lose; waiting for their answer.
  const [closeAsk, setCloseAsk] = useState<{ ids: string[]; question: string; menuTabId?: string } | null>(null);
  // The editors' texts by tab id, for the tabs whose text changed. A ref: typing must not re-render the workspace.
  const texts = useRef(new Map<string, string>());
  // Set when the tab menu closed or added tabs: the focus then goes to the active tab, as the tab it came from may be gone.
  const focusActiveTab = useRef(false);

  // Every new query in the CommandQuery context opens a new tab and activates it.
  useEffect(() => {
    const newQueries = databaseCommandQueries.filter(
      query => !processedQueryIds.current.has(query.id)
    );
    if (newQueries.length === 0) {
      return;
    }

    const openedAt = Date.now();
    const newTabs = newQueries.map(query => {
      processedQueryIds.current.add(query.id);
      tabCounter.current += 1;
      return {
        id: uuidv4(),
        // Untitled queries ("New Query for this database") are numbered; generated ones keep their name.
        title: query.name || `Query ${tabCounter.current}`,
        // Captured when the tab opens; the query bar can change it.
        target: queryTargetFor(query.connectionId, query.databaseName, databaseServerConnections),
        openedAt,
        startText: query.cmdQuery,
        restoredEdited: false,
        databaseCommandQuery: query
      };
    });

    setTabsData(prev => [...prev, ...newTabs]);
    setActiveTabId(newTabs[newTabs.length - 1].id);
  }, [databaseCommandQueries, databaseServerConnections]);

  // Once: the tabs whose text was too long to keep over the reload come back empty, and say so.
  const warnedAboutTexts = useRef(false);
  useEffect(() => {
    if (warnedAboutTexts.current) return;
    warnedAboutTexts.current = true;
    const warning = lostTextsWarning(restored);
    if (warning) {
      toast.warn(warning);
    }
  }, [restored]);

  // A view was opened, or asked for again while open: show its tab.
  useEffect(() => {
    if (lastOpened) {
      setActiveTabId(lastOpened.id);
    }
  }, [lastOpened]);

  // Results are freed once the server they came from is disconnected. After a switch (1.2d) that can be another
  // server than the tab's current one, so the run's own connection (ranOn) decides. The tabs stay open.
  useEffect(() => {
    const connectedIds = new Set(databaseServerConnections.map(c => c.connectedResult?.connectionId));
    commands
      .filter(c => c.ranOn && !connectedIds.has(c.ranOn.connectionId))
      .forEach(c => removeDatabaseSQLCommand(c.id));
  }, [databaseServerConnections, commands, removeDatabaseSQLCommand]);

  // A view shows what its connection can see, so it closes with the connection. Query tabs stay: their text is the user's.
  useEffect(() => {
    const connectedIds = new Set(databaseServerConnections.map(c => c.connectedResult?.connectionId));
    views
      .filter(v => !connectedIds.has(v.connectionId))
      .forEach(v => closeWorkspaceView(v.id));
  }, [databaseServerConnections, views, closeWorkspaceView]);

  const openTabs: StripTab[] = [
    ...tabsData.map((tab): StripTab => ({ kind: 'query', id: tab.id, openedAt: tab.openedAt, tab })),
    ...views.map((view): StripTab => ({ kind: 'view', id: view.id, openedAt: view.openedAt, view })),
  ].sort((a, b) => a.openedAt - b.openedAt);
  const arranged = arrangeTabs(openTabs.map(t => t.id), arrangement);
  const strip = arranged.ids.map(id => openTabs.find(t => t.id === id)!);

  // A view can close by itself (its server was disconnected), which leaves the remembered id pointing nowhere.
  const activeId = strip.some(t => t.id === activeTabId)
    ? activeTabId
    : (strip.length > 0 ? strip[strip.length - 1].id : null);

  // After the menu and the dialogs have given the focus back (their clean-up runs before this effect).
  useEffect(() => {
    if (!focusActiveTab.current) return;
    focusActiveTab.current = false;
    document.getElementById(`tab-${activeId}`)?.focus();
  });

  // Storing the workspace for a reload (1.13). Never in render, and the text ref is read only when the save runs.
  const saveNow = useRef<() => void>(() => undefined);
  useEffect(() => {
    saveNow.current = () => {
      save(toStoredWorkspace({
        connections: databaseServerConnections,
        queryTabs: tabsData.map(tab => {
          const text = texts.current.get(tab.id) ?? tab.startText;
          return {
            id: tab.id,
            title: tab.title,
            name: tab.databaseCommandQuery.name,
            target: tab.target,
            openedAt: tab.openedAt,
            text,
            edited: tab.restoredEdited || text !== tab.startText,
          };
        }),
        views,
        order: arranged.ids,
        pinnedCount: arranged.pinnedCount,
        activeId,
        tabCounter: tabCounter.current,
      }));
    };
  });

  const pendingSave = useRef<{ timer: number; due: number } | null>(null);
  // A newer schedule replaces an older one only when it is earlier, so typing can't hold off a save for ever.
  const scheduleSave = useCallback((delay: number) => {
    const due = Date.now() + delay;
    if (pendingSave.current && pendingSave.current.due <= due) return;
    window.clearTimeout(pendingSave.current?.timer);
    pendingSave.current = {
      due,
      timer: window.setTimeout(() => {
        pendingSave.current = null;
        saveNow.current();
      }, delay),
    };
  }, []);

  useEffect(() => {
    scheduleSave(SAVE_AFTER_CHANGE_MS);
  }, [tabsData, arrangement, activeId, views, databaseServerConnections, scheduleSave]);

  // A reload, a closed tab or a browser that goes to the background: nothing waits then.
  useEffect(() => {
    const flush = () => saveNow.current();
    const onVisibility = () => {
      if (document.visibilityState === 'hidden') flush();
    };
    window.addEventListener('pagehide', flush);
    document.addEventListener('visibilitychange', onVisibility);
    return () => {
      window.removeEventListener('pagehide', flush);
      document.removeEventListener('visibilitychange', onVisibility);
      window.clearTimeout(pendingSave.current?.timer);
      pendingSave.current = null;
    };
  }, []);

  // The query bar changed where this tab runs (1.2d). The tab's query object stays as it is, so its editor text is kept.
  function handleTargetChange(tabId: string, target: QueryTarget) {
    setTabsData(prev => prev.map(t => (t.id === tabId ? { ...t, target } : t)));
  }

  function titleOf(t: StripTab): string {
    return t.kind === 'query' ? t.tab.title : t.view.title;
  }

  // One tab: the close button, the Delete key, the middle button, Close in the menu. A view with unsaved changes asks
  // first; a query's text doesn't (as before). Several tabs at once: edited texts ask too, as one click could lose many.
  function requestClose(ids: string[], several: boolean, menuTabId?: string): void {
    const changed = strip.filter(t => ids.includes(t.id) && (t.kind === 'view'
      ? dirtyKeys.has(t.view.key)
      : several && (t.tab.restoredEdited || (texts.current.get(t.id) ?? t.tab.startText) !== t.tab.startText)));
    if (changed.length > 0) {
      setCloseAsk({ ids, question: closeTabsQuestion(ids.length, changed.map(titleOf)), menuTabId });
      return;
    }
    closeTabs(ids, menuTabId);
  }

  function closeTabs(ids: string[], menuTabId?: string): void {
    // Closing the active tab activates its left neighbour (or the new first tab).
    setActiveTabId(activeAfterClose(arranged.ids, ids, activeId, menuTabId));
    for (const closed of strip.filter(t => ids.includes(t.id))) {
      if (closed.kind === 'query') {
        // Free the tab's results (and cancel its query if it is still running).
        removeDatabaseSQLCommand(closed.tab.databaseCommandQuery.id);
        texts.current.delete(closed.id);
      } else {
        closeWorkspaceView(closed.id);
      }
    }
    setTabsData(prev => prev.filter(t => !ids.includes(t.id)));
    focusActiveTab.current = menuTabId !== undefined;
  }

  // A new query tab with the same text on the same database, next to the original. It is made here and not through the
  // CommandQuery context, whose queries always open at the end of the strip.
  function duplicateTab(original: TabData): void {
    const id = uuidv4();
    const text = texts.current.get(original.id) ?? original.startText;
    setTabsData(prev => [...prev, {
      ...original,
      id,
      title: copyTitle(original.title, tabsData.map(t => t.title)),
      openedAt: Date.now(),
      restoredEdited: false,
      databaseCommandQuery: {
        id: uuidv4(),
        name: original.databaseCommandQuery.name,
        connectionId: original.target.connectionId,
        databaseName: original.target.databaseName,
        cmdQuery: text,
        // Not even when the original ran by itself (Select Top 100): copying a text runs nothing.
        executeImmediately: false,
      },
    }]);
    // The editor reports only changes, and the copy starts with a text that may differ from startText.
    texts.current.set(id, text);
    setArrangement(placeAfter(arranged, original.id, id));
    setActiveTabId(id);
    focusActiveTab.current = true;
  }

  function openMenu(tabId: string, position: CoordPosition): void {
    setMenu({
      tabId,
      position: clampMenuPosition(position.x, position.y, TAB_MENU_SIZE, {
        scrollX: window.scrollX,
        scrollY: window.scrollY,
        innerWidth: window.innerWidth,
        innerHeight: window.innerHeight,
      }),
    });
  }

  const activeTab = strip.find(t => t.id === activeId);
  const activeDatabase = !activeTab ? null : activeTab.kind === 'query'
    ? { connectionId: activeTab.tab.target.connectionId, databaseName: activeTab.tab.target.databaseName }
    : { connectionId: activeTab.view.connectionId, databaseName: activeTab.view.databaseName ?? '' };
  const newTarget = newTabTarget(activeDatabase, lastTreeDatabase, databaseServerConnections, databaseSchemas);

  // Both can lose their tab while open: a view closes with its server.
  const menuTab = menu && strip.find(t => t.id === menu.tabId);
  const renamingTab = tabsData.find(t => t.id === renamingId);

  function renderViewTab(view: WorkspaceView) {
    const target = queryTargetFor(view.connectionId, view.databaseName ?? '', databaseServerConnections);
    const where = view.databaseName ? `${target.serverName} · ${view.databaseName}` : target.serverName;
    return (
      <Tabs.Tab
        id={view.id}
        key={view.id}
        label={view.title}
        sublabel={where}
        color={target.color}
        title={`${view.title}\n${where}`}
        pinned={arranged.ids.indexOf(view.id) < arranged.pinnedCount}
      >
        {view.content}
      </Tabs.Tab>
    );
  }

  function renderQueryTab(t: TabData) {
    return (
      <Tabs.Tab
        id={t.id}
        key={t.id}
        label={t.title}
        sublabel={`${t.target.serverName} · ${t.target.databaseName}`}
        color={t.target.color}
        title={`${t.title}\n${t.target.address || t.target.serverName} · ${t.target.databaseName}`}
        pinned={arranged.ids.indexOf(t.id) < arranged.pinnedCount}
      >
        <DatabaseCommandAndResult
          databaseCommandQuery={t.databaseCommandQuery}
          target={t.target}
          onTargetChange={target => handleTargetChange(t.id, target)}
          onTextChange={text => {
            texts.current.set(t.id, text);
            scheduleSave(SAVE_AFTER_TYPING_MS);
          }}
          key={t.id}
        />
      </Tabs.Tab>
    );
  }

  return (
    <div className="h-full overflow-hidden">
      {strip.length > 0 ? (
        <Tabs activeId={activeId}
          onSetActiveTab={setActiveTabId}
          onClose={id => requestClose([id], false)}
          onMove={(id, gap) => setArrangement(moveTab(arranged, id, gap))}
          onUnpin={id => setArrangement(togglePin(arranged, id))}
          onRename={id => setRenamingId(id)}
          onOpenMenu={openMenu}
          newTab={{
            title: newTarget ? `New query on ${newTarget.serverName} · ${newTarget.databaseName}` : noQueryTargetText(databaseServerConnections),
            disabled: !newTarget,
            onClick: () => newTarget && queryForDatabase(newTarget.connectionId, newTarget.databaseName, '',
              hasSchemas(dialectOf(databaseServerConnections, newTarget.connectionId))),
          }}
        >
          {strip.map(t => (t.kind === 'query' ? renderQueryTab(t.tab) : renderViewTab(t.view)))}
        </Tabs>
      ) : (
        <NoQueryOpen />
      )}
      {menu && menuTab && (
        <TabContextMenu
          // A right-click on another tab while the menu is open: a new menu, which takes the focus again.
          key={menu.tabId}
          tabId={menu.tabId}
          label={titleOf(menuTab)}
          isQuery={menuTab.kind === 'query'}
          tabs={arranged}
          position={menu.position}
          onClose={() => setMenu(null)}
          onTogglePin={() => setArrangement(togglePin(arranged, menu.tabId))}
          onRename={() => setRenamingId(menu.tabId)}
          onDuplicate={() => menuTab.kind === 'query' && duplicateTab(menuTab.tab)}
          onMove={gap => setArrangement(moveTab(arranged, menu.tabId, gap))}
          onCloseTab={() => requestClose([menu.tabId], false, menu.tabId)}
          onCloseTabs={ids => requestClose(ids, true, menu.tabId)}
        />
      )}
      {renamingTab && (
        <RenameTabDialog
          title={renamingTab.title}
          onRename={title => setTabsData(prev => prev.map(t => (t.id === renamingTab.id ? { ...t, title } : t)))}
          onClose={() => setRenamingId(null)}
        />
      )}
      {closeAsk && (
        <DiscardChangesConfirm
          text={closeAsk.question}
          confirmLabel={closeAsk.ids.length === 1 ? 'Close tab' : 'Close tabs'}
          onConfirm={() => {
            closeTabs(closeAsk.ids, closeAsk.menuTabId);
            setCloseAsk(null);
          }}
          onClose={() => setCloseAsk(null)}
        />
      )}
    </div>
  );
}

export default Mainbar;
