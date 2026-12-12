import { describe, expect, it } from 'vitest';
import type { ServerSession } from '../../models/activity/serverActivity';
import { blockingPids, bytesText, countText, durationText } from './activityFormat';

function session(pid: number, blockedBy: number[]): ServerSession {
  return {
    pid, database: null, userName: null, applicationName: null, clientAddress: null, state: null,
    waitEvent: null, querySeconds: null, transactionSeconds: null, query: null, blockedBy,
  };
}

describe('bytesText', () => {
  it('shows small sizes as whole bytes', () => {
    expect(bytesText(0)).toBe('0 B');
    expect(bytesText(512)).toBe('512 B');
    expect(bytesText(1023)).toBe('1023 B');
  });

  it('steps in 1024 with three significant digits from kB up', () => {
    expect(bytesText(1024)).toBe('1.00 kB');
    expect(bytesText(1536)).toBe('1.50 kB');
    expect(bytesText(Math.round(23.4 * 1024 * 1024))).toBe('23.4 MB');
    expect(bytesText(Math.round(1.2 * 1024 ** 3))).toBe('1.20 GB');
  });

  it('shows 100 and up as whole numbers and never as 1024 of a unit', () => {
    expect(bytesText(250 * 1024)).toBe('250 kB');
    expect(bytesText(1023.9 * 1024)).toBe('1.00 MB');
  });
});

describe('durationText', () => {
  it('is empty without a value', () => {
    expect(durationText(null)).toBe('');
  });

  it('shows seconds, minutes, hours and days with the next smaller part', () => {
    expect(durationText(0)).toBe('0 s');
    expect(durationText(4)).toBe('4 s');
    expect(durationText(125)).toBe('2 min 5 s');
    expect(durationText(3 * 3600 + 12 * 60)).toBe('3 h 12 min');
    expect(durationText(2 * 86400 + 4 * 3600)).toBe('2 d 4 h');
  });

  it('leaves out a smaller part that is zero', () => {
    expect(durationText(120)).toBe('2 min');
    expect(durationText(3600)).toBe('1 h');
    expect(durationText(86400)).toBe('1 d');
  });
});

describe('countText', () => {
  it('groups digits with the browser locale and shows a dash for null', () => {
    expect(countText(1234567)).toBe((1234567).toLocaleString());
    expect(countText(0)).toBe('0');
    expect(countText(null)).toBe('—');
  });
});

describe('blockingPids', () => {
  it('collects the pids other sessions wait for', () => {
    const sessions = [session(1, []), session(2, [1]), session(3, [1, 2])];
    expect(blockingPids(sessions)).toEqual(new Set([1, 2]));
  });

  it('is empty when nobody waits', () => {
    expect(blockingPids([session(1, []), session(2, [])]).size).toBe(0);
  });
});
