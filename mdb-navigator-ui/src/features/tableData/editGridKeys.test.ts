import { describe, expect, it } from 'vitest';
import { gridKeyAction, needsDialog } from './editGridKeys';

describe('gridKeyAction', () => {
  it('moves one cell with the arrow keys', () => {
    expect(gridKeyAction('ArrowUp', false, false)).toEqual({ type: 'move', rowDelta: -1, columnDelta: 0 });
    expect(gridKeyAction('ArrowDown', false, false)).toEqual({ type: 'move', rowDelta: 1, columnDelta: 0 });
    expect(gridKeyAction('ArrowLeft', false, false)).toEqual({ type: 'move', rowDelta: 0, columnDelta: -1 });
    expect(gridKeyAction('ArrowRight', false, false)).toEqual({ type: 'move', rowDelta: 0, columnDelta: 1 });
  });

  it('moves right with Tab and left with Shift+Tab', () => {
    expect(gridKeyAction('Tab', false, false)).toEqual({ type: 'move', rowDelta: 0, columnDelta: 1 });
    expect(gridKeyAction('Tab', true, false)).toEqual({ type: 'move', rowDelta: 0, columnDelta: -1 });
  });

  it('edits with Enter and F2, and in the dialog with Shift+F2', () => {
    expect(gridKeyAction('Enter', false, false)).toEqual({ type: 'edit' });
    expect(gridKeyAction('F2', false, false)).toEqual({ type: 'edit' });
    expect(gridKeyAction('F2', true, false)).toEqual({ type: 'editInDialog' });
  });

  it('copies with Ctrl+C, also with Caps Lock on', () => {
    expect(gridKeyAction('c', false, true)).toEqual({ type: 'copy' });
    expect(gridKeyAction('C', false, true)).toEqual({ type: 'copy' });
    expect(gridKeyAction('c', false, false)).toEqual({ type: 'none' });
  });

  it('leaves Ctrl+Shift+C to the browser', () => {
    expect(gridKeyAction('C', true, true)).toEqual({ type: 'none' });
    expect(gridKeyAction('c', true, true)).toEqual({ type: 'none' });
  });

  it('ignores other keys, and any other key held with Ctrl', () => {
    expect(gridKeyAction('a', false, false)).toEqual({ type: 'none' });
    expect(gridKeyAction('Escape', false, false)).toEqual({ type: 'none' });
    expect(gridKeyAction('ArrowDown', false, true)).toEqual({ type: 'none' });
    expect(gridKeyAction('Enter', false, true)).toEqual({ type: 'none' });
    expect(gridKeyAction('Tab', false, true)).toEqual({ type: 'none' });
  });
});

describe('needsDialog', () => {
  it('is false for NULL and short single-line text', () => {
    expect(needsDialog(null)).toBe(false);
    expect(needsDialog('')).toBe(false);
    expect(needsDialog('hello')).toBe(false);
  });

  it('is true for a line break, either kind', () => {
    expect(needsDialog('a\nb')).toBe(true);
    expect(needsDialog('a\r\nb')).toBe(true);
    expect(needsDialog('a\rb')).toBe(true);
  });

  it('allows 200 characters in place and sends 201 to the dialog', () => {
    expect(needsDialog('x'.repeat(200))).toBe(false);
    expect(needsDialog('x'.repeat(201))).toBe(true);
  });
});
