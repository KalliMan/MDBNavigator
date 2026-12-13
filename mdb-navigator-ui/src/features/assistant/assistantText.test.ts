import { describe, expect, it } from 'vitest';
import { cannotAsk, cleanAnswerText, providerList, sentToNotice } from './assistantText';

// Built from code points, so the test file holds no invisible characters.
const NARROW_NO_BREAK_SPACE = String.fromCharCode(0x202f);
const NO_BREAK_SPACE = String.fromCharCode(0x00a0);
const FIGURE_SPACE = String.fromCharCode(0x2007);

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
    expect(sentToNotice(['A', 'B'])).toBe(
      "Your text and this database's table and column names are sent to A or B. Check what it suggests before you run it."
    );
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
});
