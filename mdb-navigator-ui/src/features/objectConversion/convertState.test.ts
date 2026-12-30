import { AxiosError, type AxiosResponse } from 'axios';
import { describe, expect, it } from 'vitest';
import type { Conversion, ConvertRequest, ObjectCreated } from '../../models/objectConversion/objectConversion';
import { convertReducer, convertView, createReport, createRequestFailure, newKind, type ConvertPhase, type ReviewedConversion } from './convertState';

const request: ConvertRequest = {
  sourceConnectionId: 'a', sourceDatabase: 'pagila', sourceSchema: 'public', sourceName: 'f', kind: 'Function',
  targetConnectionId: 'b', targetDatabase: 'shop', targetSchema: 'dbo', targetName: 'f', replace: false,
};

const conversion = (overrides: Partial<Conversion> = {}): Conversion => ({
  notConverted: null, statement: 'CREATE FUNCTION f', whyNotCreate: null, script: '-- x\nCREATE FUNCTION f', checks: [],
  provider: 'AI', schemaTruncated: false, ...overrides,
});

const reviewed = (overrides: Partial<Conversion> = {}): ReviewedConversion =>
  ({ request, conversion: { ...conversion(overrides), script: 's' } });

const result = (status: ObjectCreated['status'], overrides: Partial<ObjectCreated> = {}): ObjectCreated =>
  ({ status, error: null, note: null, oldDefinition: null, ...overrides });

const converting: ConvertPhase = { kind: 'converting', id: '1' };
const converted = (answer: Conversion, id = '1') =>
  convertReducer(converting, { type: 'converted', id, request, conversion: answer });
const failedCreate: ConvertPhase = { kind: 'result', outcome: { type: 'create', reviewed: reviewed(), result: result('Failed') } };

describe('convertReducer', () => {
  it('converts from the form only', () => {
    expect(convertReducer({ kind: 'form' }, { type: 'convert', id: '1' })).toEqual(converting);
    const review: ConvertPhase = { kind: 'review', reviewed: reviewed() };
    expect(convertReducer(review, { type: 'convert', id: '2' })).toBe(review);
  });

  it('goes to the review, or to the report when there is no script', () => {
    expect(converted(conversion())).toEqual({ kind: 'review', reviewed: { request, conversion: conversion() } });
    const checks = [{ kind: 'Check' as const, text: 'x' }];
    expect(converted(conversion({ notConverted: 'Why.', script: null, statement: null, checks })))
      .toEqual({ kind: 'result', outcome: { type: 'notConverted', reason: 'Why.', checks } });
  });

  it('drops the answer of another request', () => {
    expect(converted(conversion(), '2')).toBe(converting);
    expect(convertReducer(converting, { type: 'convertFailed', id: '2', message: 'm' })).toBe(converting);
  });

  it('shows why the request failed, until the form is changed', () => {
    const failed = convertReducer(converting, { type: 'convertFailed', id: '1', message: 'No AI.' });
    expect(failed).toEqual({ kind: 'form', error: 'No AI.' });
    expect(convertReducer(failed, { type: 'edited' })).toEqual({ kind: 'form' });
  });

  it('creates only a statement that the app can run', () => {
    expect(convertReducer({ kind: 'review', reviewed: reviewed() }, { type: 'create', id: '2' }))
      .toEqual({ kind: 'creating', id: '2', reviewed: reviewed() });
    const without: ConvertPhase = { kind: 'review', reviewed: reviewed({ statement: null }) };
    expect(convertReducer(without, { type: 'create', id: '2' })).toBe(without);
  });

  it('reports what Create did', () => {
    const creating: ConvertPhase = { kind: 'creating', id: '2', reviewed: reviewed() };
    expect(convertReducer(creating, { type: 'created', id: '2', result: result('Failed') })).toEqual(failedCreate);
    expect(convertReducer(creating, { type: 'created', id: '3', result: result('Created') })).toBe(creating);
  });

  it('goes back from the review to the form, and from a failed creation to the review', () => {
    expect(convertReducer({ kind: 'review', reviewed: reviewed() }, { type: 'back' })).toEqual({ kind: 'form' });
    expect(convertReducer(failedCreate, { type: 'back' })).toEqual({ kind: 'review', reviewed: reviewed() });
    expect(convertReducer({ kind: 'result', outcome: { type: 'notConverted', reason: 'r', checks: [] } }, { type: 'back' }))
      .toEqual({ kind: 'form' });
  });

  it('has no way back after Created or Unknown', () => {
    for (const status of ['Created', 'Unknown'] as const) {
      const phase: ConvertPhase = { kind: 'result', outcome: { type: 'create', reviewed: reviewed(), result: result(status) } };
      expect(convertReducer(phase, { type: 'back' })).toBe(phase);
    }
  });
});

describe('convertView', () => {
  it('keeps the form while converting and the review while creating', () => {
    expect(convertView(converting)).toBe('form');
    expect(convertView({ kind: 'creating', id: '1', reviewed: reviewed() })).toBe('review');
    expect(convertView(failedCreate)).toBe('result');
  });
});

describe('newKind', () => {
  const changed = [{ kind: 'Changed' as const, text: 'The procedure became a function.' }];

  it('turns a procedure and a function into each other on a "Changed" check', () => {
    expect(newKind('Procedure', changed)).toBe('Function');
    expect(newKind('Function', changed)).toBe('Procedure');
    expect(newKind('Procedure', [{ kind: 'Check', text: 'x' }])).toBe('Procedure');
    expect(newKind('View', changed)).toBe('View');
  });
});

describe('createReport', () => {
  it('says what was created', () => {
    expect(createReport(result('Created'), 'public.f', false)).toEqual({ tone: 'success', text: 'Created public.f.' });
  });

  it('says why not, and when replacing that the old one is there', () => {
    const failed = result('Failed', { error: 'syntax error' });
    expect(createReport(failed, 'f', false).text).toBe('Not created: syntax error.');
    expect(createReport(failed, 'f', true).text).toBe('Not created: syntax error. The old one is still there.');
  });

  it('says when the old one is gone', () => {
    expect(createReport(result('Failed', { error: 'No.', oldDefinition: 'CREATE' }), 'f', true).text)
      .toBe("Not created: No. The old one was dropped and couldn't be made again.");
  });

  it("says when it isn't known", () => {
    expect(createReport(result('Unknown'), 'f', false).text)
      .toBe("The server didn't answer in time, so it isn't known whether it was created. Refresh the tree to see.");
  });
});

describe('createRequestFailure', () => {
  const answered = (status: number, message: string) =>
    new AxiosError('x', AxiosError.ERR_BAD_RESPONSE, undefined, undefined, { status, data: { message } } as AxiosResponse);

  it('is a failure when the server refused the request', () => {
    expect(createRequestFailure(answered(400, 'Not one statement.'))).toMatchObject({ status: 'Failed', error: 'Not one statement.' });
  });

  it('is unknown when the answer is missing or the server broke', () => {
    expect(createRequestFailure(answered(503, 'It is not known.')).status).toBe('Unknown');
    expect(createRequestFailure(new AxiosError('Network Error', AxiosError.ERR_NETWORK)).status).toBe('Unknown');
  });
});
