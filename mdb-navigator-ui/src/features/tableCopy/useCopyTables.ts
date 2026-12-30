import { useCallback, useEffect, useReducer, useRef } from 'react';
import { toast } from 'react-toastify';
import { v4 as uuidv4 } from 'uuid';
import agent from '../../services/apiAgent';
import { getHubConnection, subscribeHubStatus, waitUntilConnected } from '../../services/commandResultHub';
import { getErrorMessage } from '../../utils/errorMessage';
import type {
  BatchTableReview, CopyTablesSource, TableCopyBatchFinished, TableCopyBatchProgress, TableCopyBatchTableFinished,
} from '../../models/tableCopy/tableCopyBatch';
import { batchRequest, type CopyTablesForm } from './copyTablesForm';
import { copyTablesReducer } from './copyTablesState';
import { reviewErrorText } from './tableCopyReview';

// One copy of several tables, as useTableCopy for one: reviews it (to another database type), starts it, follows its hub
// messages, stops it. The copy runs on the server whatever this tab does, so the hook only mirrors what the hub says.
export default function useCopyTables(source: CopyTablesSource) {
  const [phase, dispatch] = useReducer(copyTablesReducer, { kind: 'form' });
  // True from the moment the start request is sent: a hub connection that drops before that is the start's own
  // problem (waitUntilConnected rejects and the start fails), not a copy whose outcome is lost.
  const postedRef = useRef(false);
  // The review on its way.
  const reviewRef = useRef<AbortController | null>(null);

  // Registered before a copy is posted, so no message of it can arrive unheard.
  useEffect(() => {
    const connection = getHubConnection();
    const onProgress = (message: TableCopyBatchProgress) => dispatch({ type: 'progress', message });
    const onTableFinished = (message: TableCopyBatchTableFinished) => dispatch({ type: 'tableFinished', message });
    const onFinished = (message: TableCopyBatchFinished) => dispatch({ type: 'finished', message });
    connection.on('TableCopyBatchProgress', onProgress);
    connection.on('TableCopyBatchTableFinished', onTableFinished);
    connection.on('TableCopyBatchFinished', onFinished);
    const unsubscribe = subscribeHubStatus(status => {
      if (status === 'disconnected' && postedRef.current) {
        dispatch({ type: 'hubLost' });
      }
    });
    return () => {
      connection.off('TableCopyBatchProgress', onProgress);
      connection.off('TableCopyBatchTableFinished', onTableFinished);
      connection.off('TableCopyBatchFinished', onFinished);
      unsubscribe();
    };
  }, []);

  // A closed dialog has no use for the answer; the server stops reading the catalogs.
  useEffect(() => () => reviewRef.current?.abort(), []);

  const review = useCallback(async (form: CopyTablesForm, tables: string[]) => {
    const reviewId = uuidv4();
    const controller = new AbortController();
    reviewRef.current = controller;
    dispatch({ type: 'review', reviewId, total: tables.length });
    try {
      // In parts: the server answers with what it has after a while, so that no request runs into the browser's time limit.
      const done: BatchTableReview[] = [];
      while (done.length < tables.length) {
        const answer = await agent.tableCopyApi.reviewBatch(batchRequest(source, form, tables.slice(done.length)), controller.signal);
        // Can't be by the contract; without this a wrong answer would ask for ever.
        if (answer.tables.length === 0) {
          throw new Error('The server reviewed no table.');
        }
        done.push(...answer.tables);
        dispatch({ type: 'reviewProgress', reviewId, done: done.length });
      }
      dispatch({ type: 'reviewed', reviewId, reviewed: { form, tables: done } });
    } catch (error) {
      // The reducer ignores it when the review was cancelled: no phase has this id any more.
      dispatch({ type: 'reviewFailed', reviewId, message: reviewErrorText(error) });
    }
  }, [source]);

  const edited = useCallback(() => {
    reviewRef.current?.abort();
    dispatch({ type: 'edited' });
  }, []);

  const start = useCallback(async (form: CopyTablesForm, tables: string[]) => {
    const copyId = uuidv4();
    postedRef.current = false;
    dispatch({ type: 'start', copyId, tables });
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
      await agent.tableCopyApi.startBatch({ copyId, ...batchRequest(source, form, tables) });
      // Progress and the outcomes follow as hub messages.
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
    // The outcome is TableCopyBatchFinished with Cancelled. A failed request was toasted by the API layer.
    void agent.tableCopyApi.cancel(phase.copyId).catch(() => undefined);
  }, [phase]);

  const back = useCallback(() => dispatch({ type: 'back' }), []);

  return { phase, review, edited, start, stop, back };
}
