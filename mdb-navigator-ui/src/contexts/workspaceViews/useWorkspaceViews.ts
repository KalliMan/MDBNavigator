import { useContext } from 'react';
import { WorkspaceViewsContext } from './WorkspaceViewsContext';

export default function useWorkspaceViews() {
  const context = useContext(WorkspaceViewsContext);
  if (!context) {
    throw new Error('useWorkspaceViews must be used inside WorkspaceViewsProvider');
  }
  return context;
}
