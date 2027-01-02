import { RefObject, useEffect, useMemo, useRef } from 'react';
import ErRelation from './ErRelation';
import ErTable from './ErTable';
import { Point, Transform, zoomAt } from './erGeometry';
import { Box } from './erLayout';
import { ErRelationModel, ErTableModel } from './erModel';

interface Props {
  tables: ErTableModel[];
  relations: ErRelationModel[];
  // Where each table stands now: the layout's box, or where the user dragged it.
  boxes: Map<string, Box>;
  transform: Transform;
  onTransformChange: (transform: Transform) => void;
  onMoveTable: (key: string, corner: Point) => void;
  selectedKey: string | null;
  onSelect: (key: string | null) => void;
  onOpenTable: (table: ErTableModel) => void;
  // The schema's name isn't shown, not even in a table's hover text.
  hideSchema: boolean;
  // The drawing's SVG, which the caller saves as a picture.
  svgRef: RefObject<SVGSVGElement | null>;
}

interface Drag {
  kind: 'pan' | 'table';
  pointerId: number;
  startX: number;
  startY: number;
  // The transform's x and y (pan) or the table's corner (table) when the press began.
  originX: number;
  originY: number;
  // The table under the press, if any (a click on it selects it).
  key: string | null;
  moved: boolean;
}

// A press that moves less than this is a click.
const CLICK_DISTANCE = 4;
// Two clicks on one table within this many milliseconds are a double click.
const DOUBLE_CLICK_MS = 400;
// Wheel zoom: one notch (a deltaY of 100) is 10%; smaller deltas (a trackpad) zoom less.
const ZOOM_PER_NOTCH = 1.1;

// The drawing: one SVG, with a group that carries the pan and zoom. Relations first, so tables are drawn over them.
// Pointer events are handled once here (not per box): a press on a header drags that table, a press anywhere else
// pans, and a press that does not move is a click (select) or, twice on one table, a double click (open its rows).
// It is not left to the browser's click and dblclick events, because the pointer is captured and those would
// then land on the SVG instead of the table.
export default function ErCanvas({
  tables, relations, boxes, transform, onTransformChange, onMoveTable, selectedKey, onSelect, onOpenTable, hideSchema, svgRef,
}: Props) {
  const dragRef = useRef<Drag | null>(null);
  const lastClickRef = useRef<{ key: string; time: number } | null>(null);
  // The wheel listener lives as long as the SVG, so it reads these instead of closing over each render's values.
  const transformRef = useRef(transform);
  transformRef.current = transform;
  const onTransformChangeRef = useRef(onTransformChange);
  onTransformChangeRef.current = onTransformChange;
  const boxesRef = useRef(boxes);
  boxesRef.current = boxes;

  // Added by hand because React's onWheel is passive: it could not stop the page from scrolling.
  useEffect(() => {
    const svg = svgRef.current;
    if (!svg) {
      return;
    }
    function handleWheel(e: WheelEvent) {
      e.preventDefault();
      const rect = svg!.getBoundingClientRect();
      const notches = Math.min(Math.abs(e.deltaY), 100) / 100;
      const factor = ZOOM_PER_NOTCH ** (e.deltaY < 0 ? notches : -notches);
      onTransformChangeRef.current(zoomAt(transformRef.current, { x: e.clientX - rect.left, y: e.clientY - rect.top }, factor));
    }
    svg.addEventListener('wheel', handleWheel, { passive: false });
    return () => svg.removeEventListener('wheel', handleWheel);
  }, [svgRef]);

  function handlePointerDown(e: React.PointerEvent<SVGSVGElement>) {
    if (e.button !== 0) {
      return;
    }
    const target = e.target as Element;
    const key = target.closest('[data-er-table]')?.getAttribute('data-er-table') ?? null;
    const box = key ? boxesRef.current.get(key) : undefined;
    const onHeader = key !== null && target.closest('[data-er-header]') !== null;
    const t = transformRef.current;
    dragRef.current = {
      kind: onHeader && box ? 'table' : 'pan',
      pointerId: e.pointerId,
      startX: e.clientX,
      startY: e.clientY,
      originX: onHeader && box ? box.x : t.x,
      originY: onHeader && box ? box.y : t.y,
      key,
      moved: false,
    };
    e.currentTarget.setPointerCapture(e.pointerId);
  }

  function handlePointerMove(e: React.PointerEvent<SVGSVGElement>) {
    const drag = dragRef.current;
    if (!drag || drag.pointerId !== e.pointerId) {
      return;
    }
    const dx = e.clientX - drag.startX;
    const dy = e.clientY - drag.startY;
    if (!drag.moved && Math.hypot(dx, dy) < CLICK_DISTANCE) {
      return;
    }
    drag.moved = true;
    if (drag.kind === 'table' && drag.key) {
      // The pointer moves on the screen; the table moves in the drawing, which is scaled.
      const k = transformRef.current.k;
      onMoveTable(drag.key, { x: drag.originX + dx / k, y: drag.originY + dy / k });
    } else {
      onTransformChangeRef.current({ ...transformRef.current, x: drag.originX + dx, y: drag.originY + dy });
    }
  }

  function handlePointerUp(e: React.PointerEvent<SVGSVGElement>) {
    const drag = dragRef.current;
    if (!drag || drag.pointerId !== e.pointerId) {
      return;
    }
    dragRef.current = null;
    if (e.currentTarget.hasPointerCapture(e.pointerId)) {
      e.currentTarget.releasePointerCapture(e.pointerId);
    }
    if (drag.moved) {
      return;
    }

    // A click.
    onSelect(drag.key);
    const now = Date.now();
    const last = lastClickRef.current;
    if (drag.key && last && last.key === drag.key && now - last.time < DOUBLE_CLICK_MS) {
      lastClickRef.current = null;
      const table = tables.find(t => t.key === drag.key);
      if (table) {
        onOpenTable(table);
      }
    } else {
      lastClickRef.current = drag.key ? { key: drag.key, time: now } : null;
    }
  }

  function handlePointerCancel() {
    dragRef.current = null;
  }

  // The selected table, the tables its relations lead to, and those relations stay at full strength.
  const related = useMemo(() => {
    if (selectedKey === null) {
      return null;
    }
    const keys = new Set<string>([selectedKey]);
    relations.forEach(r => {
      if (r.fromKey === selectedKey || r.toKey === selectedKey) {
        keys.add(r.fromKey);
        keys.add(r.toKey);
      }
    });
    return keys;
  }, [selectedKey, relations]);

  return (
    <svg ref={svgRef} className="absolute inset-0 h-full w-full cursor-grab touch-none select-none active:cursor-grabbing"
      role="img" aria-label="Diagram of the tables and their foreign keys"
      onPointerDown={handlePointerDown} onPointerMove={handlePointerMove} onPointerUp={handlePointerUp} onPointerCancel={handlePointerCancel}>
      <g transform={`translate(${transform.x} ${transform.y}) scale(${transform.k})`}>
        {relations.map(r => {
          const from = boxes.get(r.fromKey);
          const to = boxes.get(r.toKey);
          if (!from || !to) {
            return null;
          }
          const highlighted = selectedKey !== null && (r.fromKey === selectedKey || r.toKey === selectedKey);
          return <ErRelation key={r.key} relation={r} from={from} to={to} highlighted={highlighted} dimmed={selectedKey !== null && !highlighted} />;
        })}
        {tables.map(t => {
          const box = boxes.get(t.key);
          if (!box) {
            return null;
          }
          return <ErTable key={t.key} table={t} box={box} selected={t.key === selectedKey} dimmed={related !== null && !related.has(t.key)} hideSchema={hideSchema} />;
        })}
      </g>
    </svg>
  );
}
