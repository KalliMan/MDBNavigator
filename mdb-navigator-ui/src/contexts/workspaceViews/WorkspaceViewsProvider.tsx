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
