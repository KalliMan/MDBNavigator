import { useEffect, useRef, useState } from 'react';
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
import { queryTargetFor } from '../features/databaseCommand/queryTargets';
import DiscardChangesConfirm from './DiscardChangesConfirm';

interface TabData {
  id: string;
  title: string;
  target: QueryTarget;
  // Where the tab stands in the strip, among query tabs and views.
  openedAt: number;

  databaseCommandQuery: DatabaseSQLCommandQuery;
}

// One strip for query tabs and views (a diagram, a server's activity), in the order they were opened.
type StripTab =
  | { kind: 'query'; id: string; openedAt: number; tab: TabData }
  | { kind: 'view'; id: string; openedAt: number; view: WorkspaceView };

function Mainbar() {
  const { databaseCommandQueries } = useCommandQueryContext();
  const { commands, removeDatabaseSQLCommand } = useDatabaseCommandContext();
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  const { views, lastOpened, closeWorkspaceView, dirtyKeys } = useWorkspaceViews();

  const [tabsData, setTabsData] = useState<TabData[]>([]);
  // Single source of truth for the active tab (Tabs is controlled).
  const [activeTabId, setActiveTabId] = useState<string | null>(null);
  const processedQueryIds = useRef<Set<string>>(new Set());
  // Keeps tab numbers unique even after tabs are closed.
  const tabCounter = useRef(0);
  // The view tab the user asked to close while it has changes that closing would lose; waiting for their answer.
  const [closeAsk, setCloseAsk] = useState<string | null>(null);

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
        databaseCommandQuery: query
      };
    });

    setTabsData(prev => [...prev, ...newTabs]);
    setActiveTabId(newTabs[newTabs.length - 1].id);
  }, [databaseCommandQueries, databaseServerConnections]);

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

  const strip: StripTab[] = [
    ...tabsData.map((tab): StripTab => ({ kind: 'query', id: tab.id, openedAt: tab.openedAt, tab })),
    ...views.map((view): StripTab => ({ kind: 'view', id: view.id, openedAt: view.openedAt, view })),
  ].sort((a, b) => a.openedAt - b.openedAt);

  // A view can close by itself (its server was disconnected), which leaves the remembered id pointing nowhere.
  const activeId = strip.some(t => t.id === activeTabId)
    ? activeTabId
    : (strip.length > 0 ? strip[strip.length - 1].id : null);

  // The query bar changed where this tab runs (1.2d). The tab's query object stays as it is, so its editor text is kept.
  function handleTargetChange(tabId: string, target: QueryTarget) {
    setTabsData(prev => prev.map(t => (t.id === tabId ? { ...t, target } : t)));
  }

  // The close button, the Delete key. A view with unsaved changes asks first.
  function requestCloseTab(id: string): void {
    const view = views.find(v => v.id === id);
    if (view && dirtyKeys.has(view.key)) {
      setCloseAsk(id);
      return;
    }
    handleCloseTab(id);
  }

  function handleCloseTab (id: string): void {
    const index = strip.findIndex(t => t.id === id);
    if (index === -1) {
      return;
    }

    const closed = strip[index];
    if (closed.kind === 'query') {
      // Free the tab's results (and cancel its query if it is still running).
      removeDatabaseSQLCommand(closed.tab.databaseCommandQuery.id);
      setTabsData(prev => prev.filter(t => t.id !== id));
    } else {
      closeWorkspaceView(id);
    }

    // Closing the active tab activates its left neighbour (or the new first tab).
    if (activeId === id) {
      const rest = strip.filter(t => t.id !== id);
      setActiveTabId(rest.length === 0 ? null : rest[Math.max(0, index - 1)].id);
    }
  }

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
      >
        <DatabaseCommandAndResult
          databaseCommandQuery={t.databaseCommandQuery}
          target={t.target}
          onTargetChange={target => handleTargetChange(t.id, target)}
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
          onClose={requestCloseTab} >
          {strip.map(t => (t.kind === 'query' ? renderQueryTab(t.tab) : renderViewTab(t.view)))}
        </Tabs>
      ) : (
        <NoQueryOpen />
      )}
      {closeAsk && (
        <DiscardChangesConfirm
          text="Close this tab? Its pending changes will be lost."
          confirmLabel="Close tab"
          onConfirm={() => {
            handleCloseTab(closeAsk);
            setCloseAsk(null);
          }}
          onClose={() => setCloseAsk(null)}
        />
      )}
    </div>
  );
}

export default Mainbar;
