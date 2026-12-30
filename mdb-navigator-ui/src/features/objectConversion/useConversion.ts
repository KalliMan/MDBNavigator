import { useCallback, useEffect, useReducer, useRef, useState } from 'react';
import { v4 as uuidv4 } from 'uuid';
import agent from '../../services/apiAgent';
import type { ConversionRequest, ConvertRequest, ObjectCreated } from '../../models/objectConversion/objectConversion';
import { reasonOf } from '../tableCopy/tableCopyReview';
import { incompleteReason, requestKey, type CheckState } from './convertForm';
import { convertReducer, createRequestFailure, type ReviewedConversion } from './convertState';

// How long the target must stay as it is before check is asked, so typing a name doesn't send a request per key.
const CHECK_DELAY_MS = 300;

// One conversion of the dialog: asks for it, and creates the reviewed object.
export default function useConversion() {
  const [phase, dispatch] = useReducer(convertReducer, { kind: 'form' });
  // The conversion on its way.
  const convertRef = useRef<AbortController | null>(null);

  // A closed dialog has no use for the answer; the server stops asking the AI service.
  useEffect(() => () => convertRef.current?.abort(), []);

  const convert = useCallback(async (request: ConvertRequest) => {
    const id = uuidv4();
    const controller = new AbortController();
    convertRef.current = controller;
    dispatch({ type: 'convert', id });
    try {
      const conversion = await agent.objectConversionApi.convert(request, controller.signal);
      dispatch({ type: 'converted', id, request, conversion });
    } catch (error) {
      dispatch({ type: 'convertFailed', id, message: reasonOf(error) });
    }
  }, []);

  // Never aborted: the server goes on whatever the browser does, so the dialog waits for what it did.
  const create = useCallback(async ({ request, conversion }: ReviewedConversion) => {
    if (conversion.statement === null) {
      return;
    }
    const id = uuidv4();
    dispatch({ type: 'create', id });
    let result: ObjectCreated;
    try {
      result = await agent.objectConversionApi.create({ ...request, statement: conversion.statement });
    } catch (error) {
      result = createRequestFailure(error);
    }
    dispatch({ type: 'created', id, result });
  }, []);

  const edited = useCallback(() => dispatch({ type: 'edited' }), []);
  const back = useCallback(() => dispatch({ type: 'back' }), []);

  return { phase, convert, create, edited, back };
}

// What the target holds under the name (POST check), asked again a moment after the last change of the request, and
// when the form comes back after another view: the name may have been taken meanwhile. An older answer is dropped.
export function useConversionCheck(request: ConversionRequest, formOnScreen: boolean): CheckState | null {
  const [check, setCheck] = useState<CheckState | null>(null);
  const key = requestKey(request);

  useEffect(() => {
    if (!formOnScreen) {
      return;
    }
    setCheck(null);
    // Back from the key, so the effect depends on nothing that is a new object at every render.
    const asked = JSON.parse(key) as ConversionRequest;
    if (incompleteReason(asked) !== null) {
      return;
    }
    const controller = new AbortController();
    const timeout = setTimeout(() => {
      agent.objectConversionApi.check(asked, controller.signal)
        .then(result => {
          if (!controller.signal.aborted) setCheck({ key, result, error: null });
        })
        .catch((e: unknown) => {
          if (!controller.signal.aborted) setCheck({ key, result: null, error: reasonOf(e) });
        });
    }, CHECK_DELAY_MS);
    return () => {
      clearTimeout(timeout);
      controller.abort();
    };
  }, [formOnScreen, key]);

  return check;
}
