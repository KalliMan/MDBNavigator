import { useCallback, useEffect, useReducer, useRef } from 'react';
import { toast } from 'react-toastify';
import { v4 as uuidv4 } from 'uuid';
import agent from '../../services/apiAgent';
import { getHubConnection, subscribeHubStatus, waitUntilConnected } from '../../services/commandResultHub';
import { getErrorMessage } from '../../utils/errorMessage';
import type { TableCopyFinished, TableCopyProgress, TableRef } from '../../models/tableCopy/tableCopy';
import { copyRequest, type CopyForm } from './tableCopyForm';
import { reviewErrorText } from './tableCopyReview';
import { copyReducer } from './tableCopyState';

// One table copy of the dialog: reviews it (to another database type), starts it, follows its hub messages, stops it. The copy runs on the server whatever
// this tab does, so the hook only mirrors what the hub says.
export default function useTableCopy(source: TableRef) {
  const [phase, dispatch] = useReducer(copyReducer, { kind: 'form' });
  // True from the moment the start request is sent: a hub connection that drops before that is the start's own
  // problem (waitUntilConnected rejects and the start fails), not a copy whose outcome is lost.
  const postedRef = useRef(false);
  // The review on its way.
  const reviewRef = useRef<AbortController | null>(null);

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

  // A closed dialog has no use for the answer; the server stops reading the catalogs.
  useEffect(() => () => reviewRef.current?.abort(), []);

  const review = useCallback(async (form: CopyForm) => {
    const reviewId = uuidv4();
    const controller = new AbortController();
    reviewRef.current = controller;
    dispatch({ type: 'review', reviewId });
    try {
      const answer = await agent.tableCopyApi.review(copyRequest(source, form), controller.signal);
      dispatch({ type: 'reviewed', reviewId, reviewed: { form, review: answer } });
    } catch (error) {
      // The reducer ignores it when the review was cancelled: no phase has this id any more.
      dispatch({ type: 'reviewFailed', reviewId, message: reviewErrorText(error) });
    }
  }, [source]);

  const edited = useCallback(() => {
    reviewRef.current?.abort();
    dispatch({ type: 'edited' });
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
        ...copyRequest(source, form),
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

  return { phase, review, edited, start, stop, back };
}
