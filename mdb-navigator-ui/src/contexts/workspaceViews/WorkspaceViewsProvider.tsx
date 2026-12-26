import { useCallback, useMemo, useState } from 'react';
import { v4 as uuidv4 } from 'uuid';
import { WorkspaceView, WorkspaceViewInput, WorkspaceViewsContext } from './WorkspaceViewsContext';
import useWorkspaceStore from '../workspaceStore/useWorkspaceStore';
import { viewInputFor } from '../../features/workspace/viewSources';

interface State {
  views: WorkspaceView[];
  lastOpened: { id: string; seq: number } | null;
  // Keys of the views with unsaved changes (see WorkspaceViewsContextValue.dirtyKeys).
  dirtyKeys: ReadonlySet<string>;
}

export default function WorkspaceViewsProvider({ children }: React.PropsWithChildren) {
  // The views that were open before a reload (1.13).
  const { restored } = useWorkspaceStore();
  const [state, setState] = useState<State>(() => ({
    views: (restored?.views ?? []).map(v => ({ ...viewInputFor(v.source), id: v.id, openedAt: v.openedAt })),
    lastOpened: null,
    dirtyKeys: new Set(),
  }));

  const openWorkspaceView = useCallback((view: WorkspaceViewInput) => {
    // Made here and not in the updater, which React may run twice and must give the same result both times.
    const id = uuidv4();
    const openedAt = Date.now();
    setState(prev => {
      const open = prev.views.find(v => v.key === view.key);
      return {
        ...prev,
        views: open ? prev.views : [...prev.views, { ...view, id, openedAt }],
        lastOpened: { id: open ? open.id : id, seq: (prev.lastOpened?.seq ?? 0) + 1 },
      };
    });
  }, []);

  const closeWorkspaceView = useCallback((id: string) => {
    setState(prev => {
      const closing = prev.views.find(v => v.id === id);
      // A closed view has nothing left to lose.
      const dirtyKeys = closing && prev.dirtyKeys.has(closing.key)
        ? new Set([...prev.dirtyKeys].filter(k => k !== closing.key))
        : prev.dirtyKeys;
      return { ...prev, views: prev.views.filter(v => v.id !== id), dirtyKeys };
    });
  }, []);

  // A new Set on every real change (so consumers re-render), and the same one when nothing changes.
  const setViewDirty = useCallback((key: string, dirty: boolean) => {
    setState(prev => {
      if (prev.dirtyKeys.has(key) === dirty) {
        return prev;
      }
      const dirtyKeys = new Set(prev.dirtyKeys);
      if (dirty) {
        dirtyKeys.add(key);
      } else {
        dirtyKeys.delete(key);
      }
      return { ...prev, dirtyKeys };
    });
  }, []);

  const value = useMemo(
    () => ({
      views: state.views, lastOpened: state.lastOpened, openWorkspaceView, closeWorkspaceView,
      dirtyKeys: state.dirtyKeys, setViewDirty,
    }),
    [state, openWorkspaceView, closeWorkspaceView, setViewDirty],
  );

  return <WorkspaceViewsContext.Provider value={value}>{children}</WorkspaceViewsContext.Provider>;
}
