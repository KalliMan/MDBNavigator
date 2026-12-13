import { useCallback, useEffect, useReducer, useRef } from 'react';
import { toast } from 'react-toastify';
import { v4 as uuidv4 } from 'uuid';
import agent from '../../services/apiAgent';
import { getHubConnection, subscribeHubStatus, waitUntilConnected } from '../../services/commandResultHub';
import { getErrorMessage } from '../../utils/errorMessage';
import type { TableCopyFinished, TableCopyProgress, TableRef } from '../../models/tableCopy/tableCopy';
import { targetTableName, type CopyForm } from './tableCopyForm';
import { copyReducer } from './tableCopyState';

// One table copy of the dialog: starts it, follows its hub messages, stops it. The copy runs on the server whatever
// this tab does, so the hook only mirrors what the hub says.
export default function useTableCopy(source: TableRef) {
  const [phase, dispatch] = useReducer(copyReducer, { kind: 'form' });
  // True from the moment the start request is sent: a hub connection that drops before that is the start's own
  // problem (waitUntilConnected rejects and the start fails), not a copy whose outcome is lost.
  const postedRef = useRef(false);

  // Registered before a copy is posted (as for queries), so no message of it can arrive unheard. dispatch is stable,
  // so the handlers never go stale.
  useEffect(() => {
    const connection = getHubConnection();
    const onProgress = (message: TableCopyProgress) => dispatch({ type: 'progress', message });
    const onFinished = (message: TableCopyFinished) => dispatch({ type: 'finished', message });
    connection.on('TableCopyProgress', onProgress);
    connection.on('TableCopyFinished', onFinished);
    const unsubscribe = subscribeHubStatus(status => {
      if (status === 'disconnected' && postedRef.current) {
        dispatch({ type: 'hubLost' });
      }
    });
    return () => {
      connection.off('TableCopyProgress', onProgress);
      connection.off('TableCopyFinished', onFinished);
      unsubscribe();
    };
  }, []);

  const start = useCallback(async (form: CopyForm) => {
    const copyId = uuidv4();
    postedRef.current = false;
    dispatch({ type: 'start', copyId });
    try {
      // The outcome arrives only over the hub, so it must be connected before the server starts.
      await waitUntilConnected();
    } catch (error) {
      toast.error(getErrorMessage(error));
      dispatch({ type: 'startFailed' });
      return;
    }
    try {
      postedRef.current = true;
      await agent.tableCopyApi.start({
        copyId,
        sourceConnectionId: source.connectionId,
        sourceDatabase: source.databaseName,
        sourceSchema: source.schema,
        sourceTable: source.table,
        targetConnectionId: form.connectionId,
        targetDatabase: form.databaseName,
        targetSchema: form.schema,
        targetTable: targetTableName(form),
        mode: form.mode,
      });
      // Progress and the outcome follow as hub messages.
    } catch {
      // The API layer already toasted why (limit reached, validation...).
      postedRef.current = false;
      dispatch({ type: 'startFailed' });
    }
  }, [source]);

  const stop = useCallback(() => {
    if (phase.kind !== 'running') {
      return;
    }
    dispatch({ type: 'stop' });
    // The outcome is TableCopyFinished with Cancelled. A failed request was toasted by the API layer.
    void agent.tableCopyApi.cancel(phase.copyId).catch(() => undefined);
  }, [phase]);

  const back = useCallback(() => dispatch({ type: 'back' }), []);

  return { phase, start, stop, back };
}
