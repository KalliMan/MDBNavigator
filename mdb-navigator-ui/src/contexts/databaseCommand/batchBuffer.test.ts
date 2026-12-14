import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { DatabaseCommandBatchResult } from '../../models/databaseCommand/result/databaseCommandBatchResult'
import { RunMessage } from '../../models/databaseCommand/result/runMessage'
import { StatementStartedResult } from '../../models/databaseCommand/result/statementStartedResult'
import { createBatchBuffer } from './batchBuffer'
import { DatabaseCommandActions, DatabaseCommandActionTypes } from './DatabaseCommandActionType'

// FLUSH_INTERVAL_MS in batchBuffer.ts is not exported; this is its value.
const FLUSH_MS = 150

function batch(overrides: Partial<DatabaseCommandBatchResult> = {}): DatabaseCommandBatchResult {
  return {
    id: 'run-1_0',
    executionId: 'run-1',
    index: 0,
    resultSetIndex: 0,
    statementIndex: 0,
    isFirstBatch: true,
    isLastBatch: false,
    rows: [],
    truncated: false,
    skippingRest: false,
    ...overrides,
  }
}

function started(overrides: Partial<StatementStartedResult> = {}): StatementStartedResult {
  return { executionId: 'run-1', statementIndex: 0, statementCount: 3, line: 1, ...overrides }
}

function message(kind: 'notice' | 'statement' = 'notice'): RunMessage {
  if (kind === 'statement') {
    return { kind: 'statement', statementIndex: 0, line: 1, offset: 0, rowCount: 1, resultSetCount: 1, recordsAffected: -1, elapsedMs: 2 }
  }
  return { kind: 'notice', statementIndex: 0, severity: 'NOTICE', message: 'hello', detail: null, hint: null }
}

function setup() {
  const dispatch = vi.fn<(action: DatabaseCommandActions) => void>()
  const buffer = createBatchBuffer(dispatch)
  return { dispatch, buffer }
}

describe('createBatchBuffer', () => {
  beforeEach(() => {
    vi.useFakeTimers()
  })

  afterEach(() => {
    vi.useRealTimers()
  })

  it('waits for the interval, then dispatches all pushed batches once, in push order', () => {
    const { dispatch, buffer } = setup()
    const first = batch({ index: 0 })
    const second = batch({ index: 1 })

    buffer.push(first)
    buffer.push(second)
    expect(dispatch).not.toHaveBeenCalled()

    vi.advanceTimersByTime(FLUSH_MS)
    expect(dispatch).toHaveBeenCalledTimes(1)
    expect(dispatch).toHaveBeenCalledWith({ type: DatabaseCommandActionTypes.RowsAppended, payload: [first, second] })
  })

  it('puts batches pushed while a timer is running into the same dispatch', () => {
    const { dispatch, buffer } = setup()
    const first = batch({ index: 0 })
    const second = batch({ index: 1 })

    buffer.push(first)
    vi.advanceTimersByTime(100)
    buffer.push(second)
    vi.advanceTimersByTime(50)

    expect(dispatch).toHaveBeenCalledTimes(1)
    expect(dispatch).toHaveBeenCalledWith({ type: DatabaseCommandActionTypes.RowsAppended, payload: [first, second] })
  })

  it('keeps only the latest statement message of each run', () => {
    const { dispatch, buffer } = setup()

    buffer.pushStatement(started({ executionId: 'run-1', statementIndex: 0 }))
    buffer.pushStatement(started({ executionId: 'run-2', statementIndex: 0 }))
    buffer.pushStatement(started({ executionId: 'run-1', statementIndex: 1 }))
    buffer.pushStatement(started({ executionId: 'run-1', statementIndex: 2 }))
    vi.advanceTimersByTime(FLUSH_MS)

    expect(dispatch).toHaveBeenCalledTimes(2)
    expect(dispatch).toHaveBeenCalledWith({
      type: DatabaseCommandActionTypes.StatementStarted,
      payload: started({ executionId: 'run-1', statementIndex: 2 }),
    })
    expect(dispatch).toHaveBeenCalledWith({
      type: DatabaseCommandActionTypes.StatementStarted,
      payload: started({ executionId: 'run-2', statementIndex: 0 }),
    })
  })

  it('dispatches rows before statement messages on one flush', () => {
    const { dispatch, buffer } = setup()

    // The statement message is pushed first, to show the order comes from the buffer and not from the pushes.
    buffer.pushStatement(started())
    buffer.push(batch())
    vi.advanceTimersByTime(FLUSH_MS)

    const types = dispatch.mock.calls.map(call => call[0].type)
    expect(types).toEqual([DatabaseCommandActionTypes.RowsAppended, DatabaseCommandActionTypes.StatementStarted])
  })

  it('sends the messages of a run in one action, in order, with the rows in the same flush', () => {
    const { dispatch, buffer } = setup()
    const line = message('statement')
    const notice = message('notice')

    buffer.pushMessage('cmd-1', 'run-1', notice)
    buffer.push(batch())
    buffer.pushMessage('cmd-1', 'run-1', line)
    vi.advanceTimersByTime(FLUSH_MS)

    const types = dispatch.mock.calls.map(call => call[0].type)
    expect(types).toEqual([DatabaseCommandActionTypes.RowsAppended, DatabaseCommandActionTypes.MessagesAppended])
    expect(dispatch).toHaveBeenLastCalledWith({
      type: DatabaseCommandActionTypes.MessagesAppended,
      payload: { id: 'cmd-1', executionId: 'run-1', messages: [notice, line] },
    })
  })

  it('keeps the messages of two commands apart, one action each', () => {
    const { dispatch, buffer } = setup()

    buffer.pushMessage('cmd-1', 'run-1', message())
    buffer.pushMessage('cmd-2', 'run-2', message())
    buffer.pushMessage('cmd-1', 'run-1', message())
    vi.advanceTimersByTime(FLUSH_MS)

    expect(dispatch).toHaveBeenCalledTimes(2)
    const sizes = dispatch.mock.calls.map(call => (call[0] as { payload: { id: string; messages: unknown[] } }).payload)
    expect(sizes.map(p => [p.id, p.messages.length])).toEqual([['cmd-1', 2], ['cmd-2', 1]])
  })

  it('flushes messages at once on flush, so they come before the end of the run', () => {
    const { dispatch, buffer } = setup()

    buffer.pushMessage('cmd-1', 'run-1', message())
    buffer.flush()

    expect(dispatch).toHaveBeenCalledTimes(1)
    vi.advanceTimersByTime(FLUSH_MS)
    expect(dispatch).toHaveBeenCalledTimes(1)
  })

  it('flush dispatches at once and cancels the timer', () => {
    const { dispatch, buffer } = setup()

    buffer.push(batch())
    buffer.flush()
    expect(dispatch).toHaveBeenCalledTimes(1)

    vi.advanceTimersByTime(FLUSH_MS)
    expect(dispatch).toHaveBeenCalledTimes(1)
  })

  it('flush with nothing queued dispatches nothing', () => {
    const { dispatch, buffer } = setup()

    buffer.flush()
    vi.advanceTimersByTime(FLUSH_MS)

    expect(dispatch).not.toHaveBeenCalled()
  })

  it('starts a new timer for a push after a flush', () => {
    const { dispatch, buffer } = setup()

    buffer.push(batch({ index: 0 }))
    buffer.flush()
    expect(dispatch).toHaveBeenCalledTimes(1)

    const later = batch({ index: 1 })
    buffer.push(later)
    expect(dispatch).toHaveBeenCalledTimes(1)

    vi.advanceTimersByTime(FLUSH_MS)
    expect(dispatch).toHaveBeenCalledTimes(2)
    expect(dispatch).toHaveBeenLastCalledWith({ type: DatabaseCommandActionTypes.RowsAppended, payload: [later] })
  })
})
