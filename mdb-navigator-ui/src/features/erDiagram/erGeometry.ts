import { Box, HEADER_HEIGHT, ROW_HEIGHT } from './erLayout';

export interface Point { x: number; y: number; }
export interface Transform { x: number; y: number; k: number; }

export const MIN_ZOOM = 0.1;
export const MAX_ZOOM = 2.5;
const FIT_MARGIN = 24;
// How far a line goes out of a box before it turns, at least; and for a loop on one side.
const MIN_CONTROL = 40;
const LOOP_CONTROL = 60;

// The middle of a row's left or right edge.
export function rowAnchor(box: Box, rowIndex: number, side: 'left' | 'right'): Point {
  return {
    x: side === 'left' ? box.x : box.x + box.width,
    y: box.y + HEADER_HEIGHT + rowIndex * ROW_HEIGHT + ROW_HEIGHT / 2,
  };
}

// Which sides a relation leaves and enters: from's left to to's right when `to` is wholly to the left of `from`;
// from's right to to's left when it is wholly to the right; both right sides otherwise (overlapping columns, self-reference).
export function relationSides(from: Box, to: Box): { from: 'left' | 'right'; to: 'left' | 'right' } {
  if (to.x + to.width <= from.x) {
    return { from: 'left', to: 'right' };
  }
  if (to.x >= from.x + from.width) {
    return { from: 'right', to: 'left' };
  }
  return { from: 'right', to: 'right' };
}

// Two decimals are enough for a screen, and keep the path short.
function round(n: number): number {
  return Math.round(n * 100) / 100;
}

// A cubic curve between two anchors that leaves and arrives horizontally. The control distance is
// max(40, |dx| / 2); when both ends are on the same side, both controls go outward by 60.
export function relationPath(start: Point, startSide: 'left' | 'right', end: Point, endSide: 'left' | 'right'): string {
  const startDirection = startSide === 'right' ? 1 : -1;
  const endDirection = endSide === 'right' ? 1 : -1;
  const reach = startSide === endSide ? LOOP_CONTROL : Math.max(MIN_CONTROL, Math.abs(end.x - start.x) / 2);
  const c1 = { x: start.x + startDirection * reach, y: start.y };
  const c2 = { x: end.x + endDirection * reach, y: end.y };
  return `M ${round(start.x)} ${round(start.y)} C ${round(c1.x)} ${round(c1.y)} ${round(c2.x)} ${round(c2.y)} ${round(end.x)} ${round(end.y)}`;
}

// The transform that shows the whole content inside the viewport with a 24px margin; scale never above 1.
// A huge diagram is not made smaller than the zoom limit: it is better to read part of it than none.
export function fitTransform(content: { width: number; height: number }, viewport: { width: number; height: number }): Transform {
  if (content.width <= 0 || content.height <= 0) {
    return { x: 0, y: 0, k: 1 };
  }
  const k = Math.max(MIN_ZOOM, Math.min(1,
    (viewport.width - 2 * FIT_MARGIN) / content.width,
    (viewport.height - 2 * FIT_MARGIN) / content.height));
  return {
    x: (viewport.width - content.width * k) / 2,
    y: (viewport.height - content.height * k) / 2,
    k,
  };
}

// Zoom by a factor around a point of the viewport, keeping the point under it still; k is clamped to [0.1, 2.5].
export function zoomAt(transform: Transform, point: Point, factor: number): Transform {
  const k = Math.min(MAX_ZOOM, Math.max(MIN_ZOOM, transform.k * factor));
  const ratio = k / transform.k;
  return {
    x: point.x - (point.x - transform.x) * ratio,
    y: point.y - (point.y - transform.y) * ratio,
    k,
  };
}
