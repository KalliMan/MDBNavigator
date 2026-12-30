import { describe, expect, it } from 'vitest';
import { sqlDialect } from '../../models/connect/sqlDialect';
import { ServerType } from '../../types/serverTypeOptions';
import { assistantTexts, cannotAsk, cleanAnswerText, CUT_OFF_NOTICE, planSentToNotice, problemNotice, providerList, sentToNotice } from './assistantText';

// Built from code points, so the test file holds no invisible characters.
const NARROW_NO_BREAK_SPACE = String.fromCharCode(0x202f);
const NO_BREAK_SPACE = String.fromCharCode(0x00a0);
const FIGURE_SPACE = String.fromCharCode(0x2007);

describe('CUT_OFF_NOTICE', () => {
  it('says that the end is missing', () => {
    expect(CUT_OFF_NOTICE).toBe('The answer was cut off, so its end is missing.');
  });
});

describe('providerList', () => {
  it('names one provider as it is', () => {
    expect(providerList(['Cloudflare Workers AI'])).toBe('Cloudflare Workers AI');
  });

  it('joins two with "or"', () => {
    expect(providerList(['Cloudflare Workers AI', 'Groq'])).toBe('Cloudflare Workers AI or Groq');
  });

  it('separates three with commas and ends with "or"', () => {
    expect(providerList(['A', 'B', 'C'])).toBe('A, B or C');
  });

  it('gives an empty text for none', () => {
    expect(providerList([])).toBe('');
  });
});

describe('sentToNotice', () => {
  it('says what is sent and to whom', () => {
    expect(sentToNotice(['A', 'B'], assistantTexts(sqlDialect(ServerType.PostgreSQL)).names)).toBe(
      "Your text and this database's table and column names are sent to A or B. Check what it suggests before you run it."
    );
    expect(sentToNotice(['A'], assistantTexts(sqlDialect(ServerType.MongoDB)).names)).toBe(
      "Your text and this database's collection and field names are sent to A. Check what it suggests before you run it."
    );
  });
});

describe('planSentToNotice', () => {
  it('says what is sent, to whom, and what a ? means', () => {
    expect(planSentToNotice(['A', 'B'])).toBe(
      'The query, the plan text above, and the names, columns and indexes of its tables are sent to A or B. '
      + "A ? stands for a value that isn't in your query. Check what it suggests before you run it."
    );
  });
});

describe('assistantTexts', () => {
  it('names no SQL, tables or columns for MongoDB', () => {
    expect(Object.values(assistantTexts(sqlDialect(ServerType.MongoDB))).join(' ')).not.toMatch(/SQL|table|column/);
  });

  it.each([ServerType.PostgreSQL, ServerType.MSSQLServer, ServerType.MySQL, ServerType.SQLite, null])('are the same for every type with SQL (%s)', type => {
    expect(assistantTexts(sqlDialect(type))).toEqual({
      title: 'Ask AI: write SQL from a description, or explain a query', write: 'Write SQL', names: 'table and column', tables: 'tables',
    });
  });
});

describe('problemNotice', () => {
  it('says first what the reason means', () => {
    expect(problemNotice('Line 2: There is no "x" here.')).toBe('This won\'t run as it is. Line 2: There is no "x" here.');
  });
});

describe('cleanAnswerText', () => {
  it('turns the three look-alike spaces into plain spaces', () => {
    const dirty = `from${NARROW_NO_BREAK_SPACE}film${NO_BREAK_SPACE}f${FIGURE_SPACE}where`;
    expect(cleanAnswerText(dirty)).toBe('from film f where');
  });

  it('replaces every occurrence, one for one', () => {
    expect(cleanAnswerText(`a${NO_BREAK_SPACE}${NO_BREAK_SPACE}b`)).toBe('a  b');
  });

  it('leaves everything else alone', () => {
    const text = 'select 1;\n\t-- naïve “quote” — dash';
    expect(cleanAnswerText(text)).toBe(text);
  });
});

describe('cannotAsk', () => {
  const none = { question: '', sql: '', error: '' };

  it('Write: needs a request', () => {
    expect(cannotAsk('Write', none)).toBe('Describe the query you want.');
    expect(cannotAsk('Write', { ...none, question: '   \n' })).toBe('Describe the query you want.');
    expect(cannotAsk('Write', { ...none, question: 'the ten longest films' })).toBeNull();
  });

  it('Write: refuses a request over the limit, and allows exactly the limit', () => {
    expect(cannotAsk('Write', { ...none, question: 'x'.repeat(2000) })).toBeNull();
    expect(cannotAsk('Write', { ...none, question: 'x'.repeat(2001) })).toBe('At most 2000 characters.');
  });

  it('Write: ignores the fields it does not use', () => {
    expect(cannotAsk('Write', { question: 'films', sql: 'x'.repeat(30000), error: '' })).toBeNull();
  });

  it('Explain: needs SQL', () => {
    expect(cannotAsk('Explain', none)).toBe('The editor is empty.');
    expect(cannotAsk('Explain', { ...none, sql: ' \n ' })).toBe('The editor is empty.');
    expect(cannotAsk('Explain', { ...none, sql: 'select 1' })).toBeNull();
  });

  it('Explain: refuses SQL over the limit, and allows exactly the limit', () => {
    expect(cannotAsk('Explain', { ...none, sql: 'x'.repeat(20000) })).toBeNull();
    expect(cannotAsk('Explain', { ...none, sql: 'x'.repeat(20001) })).toBe('Select at most 20000 characters to explain.');
  });

  it('Fix: may be sent with any error, even a long one', () => {
    expect(cannotAsk('Fix', { question: '', sql: 'select 1', error: 'x'.repeat(50000) })).toBeNull();
  });

  it('Fix: refuses SQL over the limit', () => {
    expect(cannotAsk('Fix', { ...none, sql: 'x'.repeat(20001), error: 'boom' })).toBe('The failed query is too long to send.');
  });

  it('ExplainPlan: refuses SQL over the limit, and allows exactly the limit', () => {
    expect(cannotAsk('ExplainPlan', { ...none, sql: 'x'.repeat(20000) })).toBeNull();
    expect(cannotAsk('ExplainPlan', { ...none, sql: 'x'.repeat(20001) })).toBe('The query is too long to send.');
  });
});
