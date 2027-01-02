import { memo, useState } from 'react';
import { relationPath, relationSides, rowAnchor } from './erGeometry';
import { Box } from './erLayout';
import { ErRelationModel } from './erModel';

interface Props {
  relation: ErRelationModel;
  from: Box;
  to: Box;
  // It belongs to the selected table.
  highlighted: boolean;
  // A table is selected and this line is not its.
  dimmed: boolean;
}

// How far from the box the one-side bar and the many-side foot are, and how wide they are.
const MARK_DISTANCE = 8;
const MARK_HALF_WIDTH = 5;

// One foreign key as a line from the referencing column's row to the referenced column's row. A bar at the referenced
// end says "one", a crow's foot at the referencing end says "many", a dashed line says the columns can be null.
function ErRelation({ relation, from, to, highlighted, dimmed }: Props) {
  const [hovered, setHovered] = useState(false);
  const sides = relationSides(from, to);
  const start = rowAnchor(from, relation.fromRow, sides.from);
  const end = rowAnchor(to, relation.toRow, sides.to);
  const path = relationPath(start, sides.from, end, sides.to);

  const strong = highlighted || hovered;
  const stroke = strong ? 'stroke-accent' : 'stroke-fg-muted';
  const strokeWidth = strong ? 2 : 1.25;

  // The marks point away from their box: right of a right edge, left of a left edge.
  const startOut = sides.from === 'right' ? 1 : -1;
  const endOut = sides.to === 'right' ? 1 : -1;
  const bar = `M ${end.x + endOut * MARK_DISTANCE} ${end.y - MARK_HALF_WIDTH} V ${end.y + MARK_HALF_WIDTH}`;
  const foot = [-MARK_HALF_WIDTH, 0, MARK_HALF_WIDTH]
    .map(dy => `M ${start.x + startOut * MARK_DISTANCE} ${start.y} L ${start.x} ${start.y + dy}`)
    .join(' ');

  return (
    <g opacity={dimmed ? 0.35 : 1}>
      <path d={path} fill="none" strokeWidth={strokeWidth} strokeDasharray={relation.nullable ? '4 3' : undefined} className={stroke} />
      <path d={bar} fill="none" strokeWidth={strokeWidth} className={stroke} />
      <path d={foot} fill="none" strokeWidth={strokeWidth} className={stroke} />
      {/* A wide invisible stroke on top, so the line is easy to hover and carries the tooltip. A saved picture leaves it
          out (data-er-hit, erImage.ts). */}
      <path d={path} fill="none" stroke="transparent" strokeWidth={10} pointerEvents="stroke" data-er-hit=""
        onPointerEnter={() => setHovered(true)} onPointerLeave={() => setHovered(false)}>
        <title>{relation.tooltip}</title>
      </path>
    </g>
  );
}

export default memo(ErRelation);
