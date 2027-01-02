import { Graph, layout } from '@dagrejs/dagre';
import type { EdgeLabel, GraphLabel, NodeLabel } from '@dagrejs/dagre';
import { ErRelationModel, ErTableModel } from './erModel';

export const HEADER_HEIGHT = 28;
export const ROW_HEIGHT = 20;
export const TABLE_PADDING_BOTTOM = 6;
export const MIN_TABLE_WIDTH = 160;
export const MAX_TABLE_WIDTH = 320;
export const CHAR_WIDTH = 7;      // an estimate for the 12px UI font; text that is wider is cut with an ellipsis

const MARGIN = 20;
const GRID_GAP = 30;
// Room for the padding on both sides and the key marker.
const WIDTH_EXTRA = 44;

export interface Box { x: number; y: number; width: number; height: number; }   // x, y: the top left corner

export function tableSize(table: ErTableModel): { width: number; height: number } {
  const chars = Math.max(table.title.length, ...table.rows.map(r => (r.label + '  ' + r.type).length));
  return {
    width: Math.min(MAX_TABLE_WIDTH, Math.max(MIN_TABLE_WIDTH, chars * CHAR_WIDTH + WIDTH_EXTRA)),
    height: HEADER_HEIGHT + table.rows.length * ROW_HEIGHT + TABLE_PADDING_BOTTOM,
  };
}

// How many characters of a box's text fit: a row's name and type share what is left after the padding and key marker,
// the title has the padding only. The same estimate as tableSize, so a box that was sized to its text cuts nothing.
export function rowCharBudget(width: number): number {
  return Math.max(0, Math.floor((width - WIDTH_EXTRA) / CHAR_WIDTH));
}

export function titleCharBudget(width: number): number {
  return Math.max(0, Math.floor((width - 16) / CHAR_WIDTH));
}

// Cuts a text to n characters, the last of them an ellipsis (textLength is not used: it stretches the glyphs).
export function cutText(text: string, n: number): string {
  if (text.length <= n) {
    return text;
  }
  if (n <= 1) {
    return '…'.slice(0, Math.max(0, n));
  }
  // An emoji and other characters outside the basic plane are two units of a string. Half of one shows as a broken
  // character, and saving the diagram as PNG would fail on it (encodeURIComponent throws).
  const last = text.charCodeAt(n - 2);
  const end = last >= 0xd800 && last <= 0xdbff ? n - 2 : n - 1;
  return text.slice(0, end) + '…';
}

// A row's name and type in a budget of characters (two are the gap between them). When both do not fit, the shorter one
// keeps its text as far as it stays within its share (40% for the type, 60% for the name) and the other gets the rest.
export function fitRowText(label: string, type: string, budget: number): { label: string; type: string } {
  const available = budget - 2;
  if (label.length + type.length <= available) {
    return { label, type };
  }
  const typeShare = Math.floor(available * 0.4);
  const labelShare = available - typeShare;
  if (label.length <= labelShare) {
    return { label, type: cutText(type, available - label.length) };
  }
  if (type.length <= typeShare) {
    return { label: cutText(label, available - type.length), type };
  }
  return { label: cutText(label, labelShare), type: cutText(type, typeShare) };
}

// Tables with relations are placed by dagre (rankdir 'LR', nodesep 30, ranksep 90, margins 20; an edge runs from the
// referenced table to the referencing one, so referenced tables are on the left; self-references are not given to dagre).
// Tables without any relation go into a grid under that block: columns MAX_TABLE_WIDTH + 30 apart, about as many columns
// as the square root of their number, each row as high as its tallest table plus 30.
// dagre only decides where the boxes stand; the lines are drawn by erGeometry, from row to row.
export function layoutDiagram(tables: ErTableModel[], relations: ErRelationModel[]): { boxes: Map<string, Box>; width: number; height: number } {
  const boxes = new Map<string, Box>();
  const sizes = new Map(tables.map(t => [t.key, tableSize(t)]));

  const related = new Set<string>();
  relations.forEach(r => {
    related.add(r.fromKey);
    related.add(r.toKey);
  });
  const relatedTables = tables.filter(t => related.has(t.key));
  const loneTables = tables.filter(t => !related.has(t.key));

  let width = 0;
  let height = 0;

  if (relatedTables.length > 0) {
    // dagre's Graph defaults to any for its labels; naming them keeps what comes back typed.
    const graph = new Graph<GraphLabel, NodeLabel, EdgeLabel>();
    graph.setGraph({ rankdir: 'LR', nodesep: 30, ranksep: 90, marginx: MARGIN, marginy: MARGIN });
    graph.setDefaultEdgeLabel(() => ({}));
    relatedTables.forEach(t => graph.setNode(t.key, { ...sizes.get(t.key)! }));
    relations.forEach(r => {
      // A table that references itself is no help to the ranking; its loop is drawn by erGeometry.
      if (r.fromKey !== r.toKey) {
        graph.setEdge(r.toKey, r.fromKey);
      }
    });
    layout(graph);

    relatedTables.forEach(t => {
      const node = graph.node(t.key);
      const size = sizes.get(t.key)!;
      // dagre gives centres.
      boxes.set(t.key, { x: (node.x ?? 0) - size.width / 2, y: (node.y ?? 0) - size.height / 2, ...size });
    });
    // The graph's own size includes the margins.
    const bounds = [...boxes.values()];
    width = Math.max(graph.graph().width ?? 0, ...bounds.map(b => b.x + b.width + MARGIN));
    height = Math.max(graph.graph().height ?? 0, ...bounds.map(b => b.y + b.height + MARGIN));
  }

  if (loneTables.length > 0) {
    const columns = Math.ceil(Math.sqrt(loneTables.length));
    const pitch = MAX_TABLE_WIDTH + GRID_GAP;
    // A gap of GRID_GAP below the related block, whose own bottom margin is already in height.
    let y = relatedTables.length > 0 ? height - MARGIN + GRID_GAP : MARGIN;
    for (let start = 0; start < loneTables.length; start += columns) {
      const row = loneTables.slice(start, start + columns);
      row.forEach((t, i) => {
        const size = sizes.get(t.key)!;
        boxes.set(t.key, { x: MARGIN + i * pitch, y, ...size });
      });
      y += Math.max(...row.map(t => sizes.get(t.key)!.height)) + GRID_GAP;
    }
    width = Math.max(width, MARGIN + (Math.min(columns, loneTables.length) - 1) * pitch + MAX_TABLE_WIDTH + MARGIN);
    // The last row's gap is the bottom margin's start; the margin is MARGIN, not GRID_GAP.
    height = y - GRID_GAP + MARGIN;
  }

  return { boxes, width, height };
}
