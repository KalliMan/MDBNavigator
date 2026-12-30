import { AxiosError } from 'axios';
import type {
  Conversion, ConversionCheck, ConvertRequest, ObjectCreated, ObjectKind,
} from '../../models/objectConversion/objectConversion';
import { reasonOf } from '../tableCopy/tableCopyReview';

// A conversion together with what it was asked for: Create sends exactly this request.
export interface ReviewedConversion {
  request: ConvertRequest;
  conversion: Conversion & { script: string };
}

export type ConvertOutcome =
  // There is no script. checks: what the AI service wrote all the same.
  | { type: 'notConverted'; reason: string; checks: ConversionCheck[] }
  // Create was answered, or its request failed.
  | { type: 'create'; reviewed: ReviewedConversion; result: ObjectCreated };

// Where the Convert to… dialog is. Pure, so the transitions have unit tests.
export type ConvertPhase =
  // error: why the last request to convert failed.
  | { kind: 'form'; error?: string }
  // The form is still on screen, disabled.
  | { kind: 'converting'; id: string }
  | { kind: 'review'; reviewed: ReviewedConversion }
  // The review stays on screen.
  | { kind: 'creating'; id: string; reviewed: ReviewedConversion }
  | { kind: 'result'; outcome: ConvertOutcome };

export type ConvertEvent =
  | { type: 'convert'; id: string }
  | { type: 'converted'; id: string; request: ConvertRequest; conversion: Conversion }
  | { type: 'convertFailed'; id: string; message: string }
  // The form was changed: the error of the last conversion is not about it any more.
  | { type: 'edited' }
  | { type: 'create'; id: string }
  | { type: 'created'; id: string; result: ObjectCreated }
  | { type: 'back' };

export function convertReducer(phase: ConvertPhase, event: ConvertEvent): ConvertPhase {
  switch (event.type) {
    case 'convert':
      return phase.kind === 'form' ? { kind: 'converting', id: event.id } : phase;

    case 'converted': {
      if (phase.kind !== 'converting' || phase.id !== event.id) {
        return phase;
      }
      const { request, conversion } = event;
      const { notConverted, script, checks } = conversion;
      return notConverted !== null || script === null
        ? { kind: 'result', outcome: { type: 'notConverted', reason: notConverted ?? 'The AI service gave no script.', checks } }
        : { kind: 'review', reviewed: { request, conversion: { ...conversion, script } } };
    }

    case 'convertFailed':
      return phase.kind === 'converting' && phase.id === event.id ? { kind: 'form', error: event.message } : phase;

    case 'edited':
      return phase.kind === 'form' && phase.error !== undefined ? { kind: 'form' } : phase;

    case 'create':
      return phase.kind === 'review' && phase.reviewed.conversion.statement !== null
        ? { kind: 'creating', id: event.id, reviewed: phase.reviewed }
        : phase;

    case 'created':
      return phase.kind === 'creating' && phase.id === event.id
        ? { kind: 'result', outcome: { type: 'create', reviewed: phase.reviewed, result: event.result } }
        : phase;

    case 'back':
      if (phase.kind === 'review') {
        return { kind: 'form' };
      }
      if (phase.kind !== 'result') {
        return phase;
      }
      if (phase.outcome.type === 'notConverted') {
        return { kind: 'form' };
      }
      // To the review, not the form: the answer has cost a request.
      return phase.outcome.result.status === 'Failed' ? { kind: 'review', reviewed: phase.outcome.reviewed } : phase;
  }
}

// What the dialog shows, as far as a click meant for one view could land on another: converting keeps the form on screen,
// and creating the review.
export function convertView(phase: ConvertPhase): 'form' | 'review' | 'result' {
  switch (phase.kind) {
    case 'form':
    case 'converting':
      return 'form';
    case 'review':
    case 'creating':
      return 'review';
    case 'result':
      return 'result';
  }
}

// The kind of what the statement makes. The answer doesn't name it, but the server adds a "Changed" check exactly when a
// procedure became a function or the other way round.
export function newKind(kind: ObjectKind, checks: ConversionCheck[]): ObjectKind {
  if (kind === 'View' || !checks.some(check => check.kind === 'Changed')) {
    return kind;
  }
  return kind === 'Procedure' ? 'Function' : 'Procedure';
}

// What to report when the request of Create itself failed. The server may have run the statement when its answer is missing
// or is an error of its own (503: a repeated POST whose first run nobody saw end); otherwise it refused the request.
export function createRequestFailure(error: unknown): ObjectCreated {
  const status = error instanceof AxiosError ? error.response?.status : undefined;
  const refused = status !== undefined && status < 500;
  return { status: refused ? 'Failed' : 'Unknown', error: refused ? reasonOf(error) : null, note: null, oldDefinition: null };
}

// A database's own text ends without a full stop at times.
function sentence(text: string): string {
  return /[.!?]$/.test(text) ? text : `${text}.`;
}

export interface CreateReport {
  tone: 'success' | 'error' | 'warning';
  text: string;
}

// The first sentences of the report on Create. name: the object's, as the review shows it.
export function createReport(result: ObjectCreated, name: string, replace: boolean): CreateReport {
  if (result.status === 'Created') {
    return { tone: 'success', text: `Created ${name}.` };
  }
  if (result.status === 'Unknown') {
    return {
      tone: 'warning',
      text: "The server didn't answer in time, so it isn't known whether it was created. Refresh the tree to see.",
    };
  }
  const error = `Not created: ${sentence(result.error ?? 'Unknown error')}`;
  if (result.oldDefinition !== null) {
    return { tone: 'error', text: `${error} The old one was dropped and couldn't be made again.` };
  }
  return { tone: 'error', text: replace ? `${error} The old one is still there.` : error };
}
