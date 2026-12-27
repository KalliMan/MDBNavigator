import { describe, expect, it } from 'vitest'
import { NoticeMessage, RunMessage, StatementMessage } from '../../../models/databaseCommand/result/runMessage'
import { elapsedText, orderMessages, PREVIEW_MAX, severityClass, showStatementNumber, statementPreview, statementResultText } from './runMessages'

function statement(statementIndex: number, overrides: Partial<StatementMessage> = {}): StatementMessage {
  return { kind: 'statement', statementIndex, line: 1, offset: 0, rowCount: 0, resultSetCount: 1, recordsAffected: -1, elapsedMs: 1, ...overrides }
}

function notice(statementIndex: number, message: string): NoticeMessage {
  return { kind: 'notice', statementIndex, severity: 'NOTICE', message, detail: null, hint: null }
}

describe('orderMessages', () => {
  it('puts the statements in order', () => {
    const messages: RunMessage[] = [statement(2), statement(0), statement(1)]
    expect(orderMessages(messages).map(m => m.statementIndex)).toEqual([0, 1, 2])
  })

  it('shows a notice that arrives after its statement line before that line', () => {
    const line = statement(0)
    const late = notice(0, 'late')
    expect(orderMessages([line, late])).toEqual([late, line])
  })

  it('keeps the arrival order of the notices of one statement', () => {
    const [a, b, c] = [notice(1, 'a'), notice(1, 'b'), notice(1, 'c')]
    expect(orderMessages([a, b, statement(1), c])).toEqual([a, b, c, statement(1)])
  })

  it('keeps the notices with their own statement', () => {
    const first = notice(0, 'first')
    const second = notice(1, 'second')
    const ordered = orderMessages([statement(1), second, statement(0), first])
    expect(ordered.map(m => `${m.statementIndex}${m.kind[0]}`)).toEqual(['0n', '0s', '1n', '1s'])
  })

  it('does not change the array it is given', () => {
    const messages: RunMessage[] = [statement(1), statement(0)]
    orderMessages(messages)
    expect(messages.map(m => m.statementIndex)).toEqual([1, 0])
  })
})

describe('statementResultText', () => {
  it('counts rows, in the singular for one', () => {
    expect(statementResultText({ rowCount: 3, resultSetCount: 1, recordsAffected: -1 })).toBe('3 rows')
    expect(statementResultText({ rowCount: 1, resultSetCount: 1, recordsAffected: -1 })).toBe('1 row')
    expect(statementResultText({ rowCount: 1234, resultSetCount: 1, recordsAffected: -1 })).toBe('1,234 rows')
  })

  it('says "0 rows" for a select that returned none', () => {
    expect(statementResultText({ rowCount: 0, resultSetCount: 1, recordsAffected: -1 })).toBe('0 rows')
  })

  it('counts records affected when the statement sent no result set', () => {
    expect(statementResultText({ rowCount: 0, resultSetCount: 0, recordsAffected: 5 })).toBe('5 records affected')
    expect(statementResultText({ rowCount: 0, resultSetCount: 0, recordsAffected: 1 })).toBe('1 record affected')
    expect(statementResultText({ rowCount: 0, resultSetCount: 0, recordsAffected: 0 })).toBe('0 records affected')
  })

  it('prefers the rows when a statement has both (INSERT ... RETURNING)', () => {
    expect(statementResultText({ rowCount: 2, resultSetCount: 1, recordsAffected: 2 })).toBe('2 rows')
  })

  it('says both for documents: the answer of a write is a row', () => {
    expect(statementResultText({ rowCount: 1, resultSetCount: 1, recordsAffected: 5000 }, true)).toBe('1 row, 5,000 documents affected')
    expect(statementResultText({ rowCount: 0, resultSetCount: 1, recordsAffected: 0 }, true)).toBe('0 rows, 0 documents affected')
    expect(statementResultText({ rowCount: 20, resultSetCount: 1, recordsAffected: -1 }, true)).toBe('20 rows')
  })

  it('says "Done" when a statement without a result set reports no count (DDL)', () => {
    expect(statementResultText({ rowCount: 0, resultSetCount: 0, recordsAffected: -1 })).toBe('Done')
  })
})

describe('showStatementNumber', () => {
  const indexes = (...list: number[]) => list.map(statementIndex => ({ statementIndex }))

  it('leaves the number out only for a script of one statement', () => {
    expect(showStatementNumber(1, indexes(0))).toBe(false)
    expect(showStatementNumber(2, indexes(0))).toBe(true)
    expect(showStatementNumber(5, indexes(0, 1, 4))).toBe(true)
  })

  it('shows it for the first statement of a script whose second one failed', () => {
    expect(showStatementNumber(2, indexes(0))).toBe(true)
  })

  it('falls back to the messages when the count is not known: only statement 0 means one statement', () => {
    expect(showStatementNumber(null, indexes(0, 0))).toBe(false)
    expect(showStatementNumber(null, indexes(0, 1))).toBe(true)
    expect(showStatementNumber(null, [])).toBe(false)
  })
})

describe('elapsedText', () => {
  it('counts milliseconds below a second', () => {
    expect(elapsedText(0)).toBe('0 ms')
    expect(elapsedText(12)).toBe('12 ms')
    expect(elapsedText(999)).toBe('999 ms')
  })

  it('counts seconds with two decimals below a minute, never rounding up to 60', () => {
    expect(elapsedText(1000)).toBe('1.00 s')
    expect(elapsedText(1240)).toBe('1.24 s')
    expect(elapsedText(59_999)).toBe('59.99 s')
  })

  it('counts minutes and whole seconds above', () => {
    expect(elapsedText(60_000)).toBe('1 min 0 s')
    expect(elapsedText(125_900)).toBe('2 min 5 s')
  })
})

describe('statementPreview', () => {
  it('is the statement\'s first line, trimmed', () => {
    expect(statementPreview('select 1;\n  select 2\n    from t;', 10)).toBe('select 2')
  })

  it('skips blank lines at the start', () => {
    expect(statementPreview('select 1;\n\n  \r\n  update t set a = 1;', 9)).toBe('update t set a = 1;')
  })

  it('cuts a long line to the limit with an ellipsis', () => {
    // Letters only, so the cut lands on text and nothing is trimmed off its end.
    const preview = statementPreview(`select ${'x'.repeat(200)} from t`, 0)
    expect(preview).toHaveLength(PREVIEW_MAX)
    expect(preview.endsWith('…')).toBe(true)
  })

  it('does not cut a line of exactly the limit', () => {
    const line = 'a'.repeat(PREVIEW_MAX)
    expect(statementPreview(line, 0)).toBe(line)
  })

  it('does not end on half of an emoji', () => {
    const preview = statementPreview(`${'a'.repeat(PREVIEW_MAX - 2)}😀😀`, 0)
    expect(preview).toBe(`${'a'.repeat(PREVIEW_MAX - 2)}…`)
  })

  it('is empty when the offset is outside the text, or only white space follows', () => {
    expect(statementPreview('select 1', -1)).toBe('')
    expect(statementPreview('select 1', 8)).toBe('')
    expect(statementPreview('select 1;   \n  ', 9)).toBe('')
  })
})

describe('severityClass', () => {
  it('colours a warning, whatever the case', () => {
    expect(severityClass('WARNING')).toBe('text-warning')
    expect(severityClass('Warning')).toBe('text-warning')
  })

  it('colours an error', () => {
    expect(severityClass('Error')).toBe('text-danger')
  })

  it('leaves every other level quiet', () => {
    expect(severityClass('Note')).toBe('text-fg-muted')
    expect(severityClass('INFO')).toBe('text-fg-muted')
  })
})
