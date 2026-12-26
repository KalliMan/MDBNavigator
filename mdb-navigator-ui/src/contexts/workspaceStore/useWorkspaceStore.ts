import { useContext } from 'react';
import { WorkspaceStoreContext } from './WorkspaceStoreContext';

export default function useWorkspaceStore() {
  const context = useContext(WorkspaceStoreContext);
  if (!context) {
    throw new Error('useWorkspaceStore must be used inside WorkspaceStoreProvider');
  }
  return context;
}
