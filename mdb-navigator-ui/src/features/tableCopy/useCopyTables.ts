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
import { reasonOf, reviewErrorText } from './tableCopyReview';

// One copy of several tables, as useTableCopy for one: reviews it (to another database type), starts it, follows its hub
// messages, stops it. The copy runs on the server whatever this tab does, so the hook only mirrors what the hub says.
export default function useCopyTables(source: CopyTablesSource) {
  const [phase, dispatch] = useReducer(copyTablesReducer, { kind: 'form' });
  // True from the moment the start request is sent: a hub connection that drops before that is the start's own
  // problem (waitUntilConnected rejects and the start fails), not a copy whose outcome is lost.
  const postedRef = useRef(false);
  // The review on its way.
  const reviewRef = useRef<AbortController | null>(null);
  // The check on its way, and whether a start request is: the refs know before the next render does, so a second click
  // sends nothing.
  const checkRef = useRef<AbortController | null>(null);
  const startingRef = useRef(false);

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
  useEffect(() => () => {
    reviewRef.current?.abort();
    checkRef.current?.abort();
  }, []);

  const endCheck = useCallback(() => {
    checkRef.current?.abort();
    checkRef.current = null;
  }, []);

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

  // Replace only: asks whether the foreign keys allow it, before the user is asked.
  const check = useCallback(async (form: CopyTablesForm, tables: string[]) => {
    if (checkRef.current) {
      return;
    }
    const checkId = uuidv4();
    const controller = new AbortController();
    checkRef.current = controller;
    dispatch({ type: 'check', checkId, form, tables });
    try {
      const { refusal } = await agent.tableCopyApi.checkBatch(batchRequest(source, form, tables), controller.signal);
      // Only a clear "nothing against it" leads to the question.
      dispatch(refusal === null
        ? { type: 'checked', checkId }
        : { type: 'checkFailed', checkId, message: refusal });
    } catch (error) {
      // The reducer ignores it when the check was cancelled.
      dispatch({ type: 'checkFailed', checkId, message: `Couldn't check the foreign keys. ${reasonOf(error)}` });
    } finally {
      if (checkRef.current === controller) {
        checkRef.current = null;
      }
    }
  }, [source]);

  const edited = useCallback(() => {
    reviewRef.current?.abort();
    endCheck();
    dispatch({ type: 'edited' });
  }, [endCheck]);

  const start = useCallback(async (form: CopyTablesForm, tables: string[]) => {
    const copyId = uuidv4();
    const event = { type: 'start' as const, copyId, mode: form.mode, tables };
    // Nothing is sent that the rules refuse: a Replace only from its question.
    if (startingRef.current || copyTablesReducer(phase, event).kind !== 'starting') {
      return;
    }
    // What was checked is what is sent.
    const sent = phase.kind === 'confirm' ? phase : { form, tables };
    startingRef.current = true;
    postedRef.current = false;
    dispatch(event);
    try {
      // The outcome arrives only over the hub, so it must be connected before the server starts.
      await waitUntilConnected();
    } catch (error) {
      toast.error(getErrorMessage(error));
      startingRef.current = false;
      dispatch({ type: 'startFailed' });
      return;
    }
    try {
      postedRef.current = true;
      await agent.tableCopyApi.startBatch({ copyId, ...batchRequest(source, sent.form, sent.tables) });
      // Progress and the outcomes follow as hub messages.
    } catch {
      // The API layer already toasted why (limit reached, validation...).
      postedRef.current = false;
      dispatch({ type: 'startFailed' });
    } finally {
      startingRef.current = false;
    }
  }, [source, phase]);

  const stop = useCallback(() => {
    if (phase.kind !== 'running') {
      return;
    }
    dispatch({ type: 'stop' });
    // The outcome is TableCopyBatchFinished with Cancelled. A failed request was toasted by the API layer.
    void agent.tableCopyApi.cancel(phase.copyId).catch(() => undefined);
  }, [phase]);

  const back = useCallback(() => {
    endCheck();
    dispatch({ type: 'back' });
  }, [endCheck]);

  return { phase, review, check, edited, start, stop, back };
}
