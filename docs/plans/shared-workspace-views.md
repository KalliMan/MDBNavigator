# Shared piece: workspace views (tabs that are not queries)

Used by two plans built at the same time on separate branches: [2.2-er-diagram.md](2.2-er-diagram.md) and [2.3-server-activity.md](2.3-server-activity.md). Both branches add **exactly this code**, character for character, so that the second merge finds the same files and the same edits and merges cleanly. Do not rename, reorder, reformat or "improve" anything here. If something here does not compile or lint, make the smallest fix, and report it in your final summary so the other branch can be given the same fix.

## What it is

The tab strip in `MainBar` shows query tabs today. A diagram or a server's activity is also a tab, but has no editor and no results. A small context holds these "workspace views"; `MainBar` shows them in the same strip, in the order things were opened. A feature only calls `openWorkspaceView(...)`.

## New files

### `mdb-navigator-ui/src/contexts/workspaceViews/WorkspaceViewsContext.ts`

```ts
import { createContext, ReactNode } from 'react';

// A workspace tab that is not a query: a diagram, a server's activity. MainBar shows it in the strip of query tabs.
export interface WorkspaceView {
  id: string;
  // One tab per key: opening a key that is already open shows its tab instead of adding another.
  key: string;
  title: string;
  connectionId: string;
  // null for a view of the whole server.
  databaseName: string | null;
  // Where the tab stands in the strip, among query tabs and other views.
  openedAt: number;
  content: ReactNode;
}

export type WorkspaceViewInput = Omit<WorkspaceView, 'id' | 'openedAt'>;

export interface WorkspaceViewsContextValue {
  views: WorkspaceView[];
  // A new object on every open, also when the key was already open, so MainBar can show the tab.
  lastOpened: { id: string; seq: number } | null;
  openWorkspaceView: (view: WorkspaceViewInput) => void;
  closeWorkspaceView: (id: string) => void;
}

export const WorkspaceViewsContext = createContext<WorkspaceViewsContextValue | null>(null);
```

### `mdb-navigator-ui/src/contexts/workspaceViews/WorkspaceViewsProvider.tsx`

```tsx
import { useCallback, useMemo, useState } from 'react';
import { v4 as uuidv4 } from 'uuid';
import { WorkspaceView, WorkspaceViewInput, WorkspaceViewsContext } from './WorkspaceViewsContext';

interface State {
  views: WorkspaceView[];
  lastOpened: { id: string; seq: number } | null;
}

export default function WorkspaceViewsProvider({ children }: React.PropsWithChildren) {
  const [state, setState] = useState<State>({ views: [], lastOpened: null });

  const openWorkspaceView = useCallback((view: WorkspaceViewInput) => {
    // Made here and not in the updater, which React may run twice and must give the same result both times.
    const id = uuidv4();
    const openedAt = Date.now();
    setState(prev => {
      const open = prev.views.find(v => v.key === view.key);
      return {
        views: open ? prev.views : [...prev.views, { ...view, id, openedAt }],
        lastOpened: { id: open ? open.id : id, seq: (prev.lastOpened?.seq ?? 0) + 1 },
      };
    });
  }, []);

  const closeWorkspaceView = useCallback((id: string) => {
    setState(prev => ({ ...prev, views: prev.views.filter(v => v.id !== id) }));
  }, []);

  const value = useMemo(
    () => ({ views: state.views, lastOpened: state.lastOpened, openWorkspaceView, closeWorkspaceView }),
    [state, openWorkspaceView, closeWorkspaceView],
  );

  return <WorkspaceViewsContext.Provider value={value}>{children}</WorkspaceViewsContext.Provider>;
}
```

### `mdb-navigator-ui/src/contexts/workspaceViews/useWorkspaceViews.ts`

```ts
import { useContext } from 'react';
import { WorkspaceViewsContext } from './WorkspaceViewsContext';

export default function useWorkspaceViews() {
  const context = useContext(WorkspaceViewsContext);
  if (!context) {
    throw new Error('useWorkspaceViews must be used inside WorkspaceViewsProvider');
  }
  return context;
}
```

## Changed files

### `mdb-navigator-ui/src/contexts/DatabaseContextProvider.tsx`

Add the import after the `DatabaseSchemaContextProvider` import, and wrap `{children}` (innermost):

```tsx
import WorkspaceViewsProvider from "./workspaceViews/WorkspaceViewsProvider";
```

```tsx
          <CommandQueryContextProvider>
            <WorkspaceViewsProvider>
              {children}
            </WorkspaceViewsProvider>
          </CommandQueryContextProvider>
```

### `mdb-navigator-ui/src/layout/MainBar.tsx`

Replace the whole file with this:

```tsx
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
  const { views, lastOpened, closeWorkspaceView } = useWorkspaceViews();

  const [tabsData, setTabsData] = useState<TabData[]>([]);
  // Single source of truth for the active tab (Tabs is controlled).
  const [activeTabId, setActiveTabId] = useState<string | null>(null);
  const processedQueryIds = useRef<Set<string>>(new Set());
  // Keeps tab numbers unique even after tabs are closed.
  const tabCounter = useRef(0);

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
          onClose={(id) => handleCloseTab(id)} >
          {strip.map(t => (t.kind === 'query' ? renderQueryTab(t.tab) : renderViewTab(t.view)))}
        </Tabs>
      ) : (
        <NoQueryOpen />
      )}
    </div>
  );
}

export default Mainbar;
```

## How a feature uses it

```tsx
const { openWorkspaceView } = useWorkspaceViews();

openWorkspaceView({
  key: `diagram:${connectionId}:${databaseName}`,
  title: `Diagram · ${databaseName}`,
  connectionId,
  databaseName,
  content: <ErDiagramView connectionId={connectionId} databaseName={databaseName} />,
});
```

The view's component stays mounted while its tab is open (inactive tabs are hidden with `display: none`, see `ui/tabs/Tabs.tsx`). A view that needs to know whether it is on screen checks `element.offsetParent !== null` on its own root element.

## Checks

- `Tabs` reads `id`, `label`, `sublabel`, `color`, `title` from its children. Confirm in `ui/tabs/Tabs.tsx` that children coming from a helper function (not written inline) are still found; they are plain `Tabs.Tab` elements, so they should be.
- `npm run check` with zero warnings.
- In the browser: open two query tabs, then a view, then a third query tab: the strip shows them in that order. Open the same view again from the tree: its tab becomes active and no second tab appears. Close the active view: its left neighbour becomes active. Disconnect the server: the view's tab closes, the query tabs stay.
