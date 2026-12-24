import { memo } from 'react';
import { Box, cutText, fitRowText, HEADER_HEIGHT, ROW_HEIGHT, rowCharBudget, titleCharBudget } from './erLayout';
import { ErTableModel, tableHoverText } from './erModel';

interface Props {
  table: ErTableModel;
  box: Box;
  selected: boolean;
  // Another table is selected and this one has nothing to do with it.
  dimmed: boolean;
  hideSchema: boolean;
}

const RADIUS = 6;
const MARKER_X = 6;
const NAME_X = 36;
const RIGHT_PADDING = 8;

// One table as a box: a header with its name, then a row per column. The canvas finds the box and its header by the
// data attributes (one pointer handler for the whole drawing is cheaper than one per box). Memoised: panning and zooming
// move only the canvas's group, and dragging one box changes only that box's props.
function ErTable({ table, box, selected, dimmed, hideSchema }: Props) {
  const { width, height } = box;
  const rowBudget = rowCharBudget(width);

  return (
    <g data-er-table={table.key} transform={`translate(${box.x} ${box.y})`} opacity={dimmed ? 0.35 : 1}>
      <rect width={width} height={height} rx={RADIUS} className="fill-canvas" />
      {/* The header's top corners are round and its bottom ones square: a round band with a square one under it. */}
      <g data-er-header="" className="cursor-move">
        <rect width={width} height={HEADER_HEIGHT} rx={RADIUS} className="fill-chrome" />
        <rect y={HEADER_HEIGHT / 2} width={width} height={HEADER_HEIGHT / 2} className="fill-chrome" />
        <title>{tableHoverText(table, hideSchema)}</title>
        <text x={8} y={HEADER_HEIGHT / 2 + 4} className="fill-fg text-xs font-semibold select-none">
          {cutText(table.title, titleCharBudget(width))}
        </text>
      </g>
      <line x1={0} x2={width} y1={HEADER_HEIGHT} y2={HEADER_HEIGHT} className="stroke-line" strokeWidth={1} />
      {table.rows.map((row, index) => {
        const y = HEADER_HEIGHT + index * ROW_HEIGHT + ROW_HEIGHT / 2 + 4;
        const text = fitRowText(row.label, row.type, rowBudget);
        return (
          <g key={index}>
            {(row.isPrimaryKey || row.isForeignKey) && (
              <text x={MARKER_X} y={y} fontSize={9} className="font-semibold select-none">
                {row.isPrimaryKey && <tspan className="fill-accent-strong">PK</tspan>}
                {row.isForeignKey && <tspan dx={row.isPrimaryKey ? 2 : 0} className="fill-fg-muted">FK</tspan>}
              </text>
            )}
            <text x={NAME_X} y={y} className={`text-xs select-none ${row.column ? 'fill-fg' : 'fill-fg-muted italic'}`}>{text.label}</text>
            {text.type && (
              <text x={width - RIGHT_PADDING} y={y} textAnchor="end" className="fill-fg-muted text-xs select-none">{text.type}</text>
            )}
            {(text.label !== row.label || text.type !== row.type) && <title>{row.label} {row.type}</title>}
          </g>
        );
      })}
      <rect width={width} height={height} rx={RADIUS} fill="none" strokeWidth={selected ? 2 : 1}
        className={selected ? 'stroke-accent' : 'stroke-line'} />
    </g>
  );
}

export default memo(ErTable);
