import { createContext, ReactNode } from 'react';
import type { ViewSource } from '../../features/workspace/storedWorkspace';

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
  // What it shows, without the content: what is stored to bring the view back after a reload.
  source: ViewSource;
}

export type WorkspaceViewInput = Omit<WorkspaceView, 'id' | 'openedAt'>;

export interface WorkspaceViewsContextValue {
  views: WorkspaceView[];
  // A new object on every open, also when the key was already open, so MainBar can show the tab.
  lastOpened: { id: string; seq: number } | null;
  openWorkspaceView: (view: WorkspaceViewInput) => void;
  closeWorkspaceView: (id: string) => void;
  // Keys of views with changes that closing would lose. MainBar asks before closing one.
  dirtyKeys: ReadonlySet<string>;
  setViewDirty: (key: string, dirty: boolean) => void;
}

export const WorkspaceViewsContext = createContext<WorkspaceViewsContextValue | null>(null);
