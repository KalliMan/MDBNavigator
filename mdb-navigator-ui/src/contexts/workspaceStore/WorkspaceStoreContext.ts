import { createContext } from 'react';
import type { StoredWorkspace } from '../../features/workspace/storedWorkspace';

export interface WorkspaceStoreContextValue {
  // What was stored when the workspace was mounted, or null. Read once, for initial state.
  restored: StoredWorkspace | null;
  // Stores the workspace: sessionStorage always, localStorage too when this tab is the keeper. Does nothing after forgetWorkspace.
  save: (workspace: StoredWorkspace) => void;
}

export const WorkspaceStoreContext = createContext<WorkspaceStoreContextValue | null>(null);
