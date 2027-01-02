import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { flushSync } from 'react-dom';
import { LuNetwork } from 'react-icons/lu';
import { toast } from 'react-toastify';
import useCommandQueryContext from '../../contexts/commandQuery/useCommandQueryContext';
import useDatabaseServerConnectContext from '../../contexts/databaseServerConnect/useDatabaseServerConnect';
import { DatabaseDiagram } from '../../models/schema/diagram/databaseDiagram';
import agent from '../../services/apiAgent';
import EmptyState from '../../ui/common/EmptyState';
import Notice from '../../ui/common/Notice';
import Select from '../../ui/common/Select';
import Dropdown from '../../ui/dropdown/Dropdown';
import { downloadBlob, downloadText } from '../../utils/download';
import { getErrorMessage } from '../../utils/errorMessage';
import { exportName } from '../../utils/exportName';
import { serverTypeOf } from '../connect/connectionFeatures';
import ErCanvas from './ErCanvas';
import { fitTransform, Point, Transform, zoomAt } from './erGeometry';
import { DiagramImageFormat, diagramSvg, svgToPng } from './erImage';
import { Box, layoutDiagram } from './erLayout';
import { buildErModel, diagramSchemas, ErTableModel, hidesSchema } from './erModel';

interface Props {
  connectionId: string;
  databaseName: string;
}

const BUTTON = 'h-6 flex-none rounded-[3px] border border-line px-2.5 text-fg hover:bg-hover cursor-pointer disabled:cursor-not-allowed disabled:opacity-50';
// The buttons' step: a little more than one wheel notch, so a click is clearly visible.
const ZOOM_STEP = 1.25;
const ALL_SCHEMAS = '';

// The diagram of a database's tables and foreign keys, as the content of a workspace tab (opened from the tree's
// database menu). The tab stays mounted while it is in the background, so the view keeps its zoom, its dragged tables
// and its selection. The layout runs on load, Refresh and a schema change only; panning, zooming and dragging just
// change numbers that the canvas draws.
export default function ErDiagramView({ connectionId, databaseName }: Props) {
  const { queryCommandGetTopNTableRecords } = useCommandQueryContext();
  const { databaseServerConnections } = useDatabaseServerConnectContext();
  // Asked once, when the tab opens: after a disconnect the server type isn't known any more, and the diagram stays on the screen.
  const [hideSchema] = useState(() => hidesSchema(serverTypeOf(databaseServerConnections, connectionId)));

  const [diagram, setDiagram] = useState<DatabaseDiagram | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [schema, setSchema] = useState<string>(ALL_SCHEMAS);
  const [transform, setTransform] = useState<Transform>({ x: 0, y: 0, k: 1 });
  // Where the user dragged tables to: table key -> top left corner. Cleared by Refresh and by a schema change.
  const [dragged, setDragged] = useState<ReadonlyMap<string, Point>>(new Map());
  const [selectedKey, setSelectedKey] = useState<string | null>(null);

  const areaRef = useRef<HTMLDivElement | null>(null);
  const svgRef = useRef<SVGSVGElement | null>(null);
  // Only the latest request may set the state: Refresh or a remount can overtake a slow one.
  const requestRef = useRef(0);
  // The next fit waits until the area has a size: a tab opened in the background is hidden (display: none) and has none.
  const needsFitRef = useRef(true);

  const load = useCallback(async () => {
    const request = ++requestRef.current;
    setLoading(true);
    setError(null);
    try {
      const loaded = await agent.databaseSchemaApi.fetchDiagram(connectionId, databaseName);
      if (request !== requestRef.current) {
        return;
      }
      setDiagram(loaded);
      setDragged(new Map());
      setSelectedKey(null);
    } catch (e) {
      if (request === requestRef.current) {
        setError(getErrorMessage(e));
      }
    } finally {
      if (request === requestRef.current) {
        setLoading(false);
      }
    }
  }, [connectionId, databaseName]);

  useEffect(() => {
    void load();
  }, [load]);

  const schemas = useMemo(() => (diagram ? diagramSchemas(diagram) : []), [diagram]);
  // After Refresh the schema may be gone from the database.
  const schemaFilter = schema !== ALL_SCHEMAS && schemas.includes(schema) ? schema : null;

  const model = useMemo(() => (diagram ? buildErModel(diagram, schemaFilter) : null), [diagram, schemaFilter]);
  const layout = useMemo(() => (model ? layoutDiagram(model.tables, model.relations) : null), [model]);

  const boxes = useMemo(() => {
    if (!layout) {
      return new Map<string, Box>();
    }
    if (dragged.size === 0) {
      return layout.boxes;
    }
    // Boxes that did not move keep their object, so their tables are not drawn again.
    const result = new Map(layout.boxes);
    dragged.forEach((corner, key) => {
      const box = layout.boxes.get(key);
      if (box) {
        result.set(key, { ...box, x: corner.x, y: corner.y });
      }
    });
    return result;
  }, [layout, dragged]);

  const fitIfNeeded = useCallback(() => {
    const area = areaRef.current;
    if (!needsFitRef.current || !area || !layout || area.clientWidth === 0 || area.clientHeight === 0) {
      return;
    }
    needsFitRef.current = false;
    setTransform(fitTransform(layout, { width: area.clientWidth, height: area.clientHeight }));
  }, [layout]);

  // A new layout (first load, Refresh, schema change) is shown whole.
  useEffect(() => {
    needsFitRef.current = true;
    fitIfNeeded();
  }, [fitIfNeeded]);

  // The tab was hidden when the layout came, and is shown now.
  useEffect(() => {
    const area = areaRef.current;
    if (!area) {
      return;
    }
    const observer = new ResizeObserver(fitIfNeeded);
    observer.observe(area);
    return () => observer.disconnect();
  }, [fitIfNeeded]);

  function handleFit() {
    needsFitRef.current = true;
    fitIfNeeded();
  }

  function handleZoom(factor: number) {
    const area = areaRef.current;
    if (area) {
      setTransform(current => zoomAt(current, { x: area.clientWidth / 2, y: area.clientHeight / 2 }, factor));
    }
  }

  function handleSchemaChange(value: string) {
    setSchema(value);
    setDragged(new Map());
    setSelectedKey(null);
  }

  const handleMoveTable = useCallback((key: string, corner: Point) => {
    setDragged(current => new Map(current).set(key, corner));
  }, []);

  function handleOpenTable(table: ErTableModel) {
    // Shows its first 100 rows, as the tree's "Select TOP 100 Records" does. A failure is already a toast.
    void queryCommandGetTopNTableRecords(connectionId, databaseName, table.schema, table.name, 100);
  }

  // The picture shows the diagram as it stands, dragged tables included, but no selection.
  async function handleSave(format: DiagramImageFormat) {
    const svg = svgRef.current;
    if (!svg) {
      return;
    }
    try {
      // The picture is a copy of what is on screen, so the selection (and the dimming that goes with it) is taken off
      // the screen first, at once (flushSync), and put back right after: no frame is painted in between.
      const selected = selectedKey;
      flushSync(() => setSelectedKey(null));
      let image: ReturnType<typeof diagramSvg>;
      try {
        image = diagramSvg(svg);
      } finally {
        setSelectedKey(selected);
      }

      const what = schemaFilter ? `${schemaFilter}_diagram` : 'diagram';
      const fileName = exportName(databaseName, what, new Date(), format);
      if (format === 'svg') {
        downloadText(fileName, image.text, 'image/svg+xml');
        return;
      }
      const { blob, scale } = await svgToPng(image.text, image.width, image.height);
      downloadBlob(fileName, blob);
      if (scale < 1) {
        toast.info('The diagram is very large, so the PNG is smaller than the drawing. An SVG stays sharp at any size.');
      }
    } catch {
      toast.error("Couldn't make the image.");
    }
  }

  const hasTables = !!model && model.tables.length > 0;

  return (
    <div className="flex h-full flex-col">
      <div className="flex h-9 flex-none items-center gap-2 border-b border-line-subtle bg-chrome pl-2 pr-3 text-xs">
        {schemas.length > 1 && (
          <div className="w-44 flex-none">
            <Select id={`diagram-schema-${connectionId}-${databaseName}`} value={schemaFilter ?? ALL_SCHEMAS}
              values={[{ text: 'All schemas', value: ALL_SCHEMAS }, ...schemas.map(s => ({ text: s, value: s }))]}
              onChange={handleSchemaChange} label="Schema" />
          </div>
        )}
        {model && (
          <span className="truncate text-fg-muted">
            {model.tables.length} {model.tables.length === 1 ? 'table' : 'tables'} · {model.relations.length} {model.relations.length === 1 ? 'relation' : 'relations'}
          </span>
        )}
        {diagram?.truncated && <span className="truncate text-fg-muted">Showing the first {diagram.tables.length} tables.</span>}
        <span className="flex-1" />
        <button type="button" className={BUTTON} onClick={handleFit} disabled={!hasTables}>Fit</button>
        <button type="button" className={BUTTON} aria-label="Zoom out" title="Zoom out" onClick={() => handleZoom(1 / ZOOM_STEP)} disabled={!hasTables}>−</button>
        <span className="w-10 flex-none text-center tabular-nums text-fg-muted">{Math.round(transform.k * 100)}%</span>
        <button type="button" className={BUTTON} aria-label="Zoom in" title="Zoom in" onClick={() => handleZoom(ZOOM_STEP)} disabled={!hasTables}>+</button>
        <Dropdown
          ariaLabel="Save diagram"
          heading="Save as image"
          label={<span className="whitespace-nowrap">Save as image</span>}
          disabled={!hasTables}
          minWidth={200}
          // The keys are the DiagramImageFormat literals below.
          onSelect={key => void handleSave(key as DiagramImageFormat)}
          options={[
            { key: 'png', content: <span className="flex items-center justify-between gap-6">PNG picture<span className="text-xs text-fg-muted">.png</span></span> },
            { key: 'svg', content: <span className="flex items-center justify-between gap-6">SVG drawing<span className="text-xs text-fg-muted">.svg</span></span> },
          ]}
        />
        <button type="button" className={BUTTON} onClick={() => void load()} disabled={loading}>Refresh</button>
      </div>
      {/* Always mounted, so the resize observer sees the area when its tab is shown. */}
      <div ref={areaRef} className="relative min-h-0 flex-1 overflow-hidden bg-canvas">
        {error && (
          <div className="absolute inset-x-0 top-0 z-10 flex items-start gap-3 p-4">
            <div className="min-w-0 flex-1"><Notice tone="error">{error}</Notice></div>
            <button type="button" className={BUTTON} onClick={() => void load()} disabled={loading}>Retry</button>
          </div>
        )}
        {loading && !diagram && !error && <EmptyState icon={<LuNetwork size={28} />} title="Reading the tables…" />}
        {diagram && model && !hasTables && (
          <EmptyState icon={<LuNetwork size={28} />} title={schemaFilter ? 'This schema has no tables.' : 'This database has no tables.'} />
        )}
        {model && layout && hasTables && (
          <ErCanvas tables={model.tables} relations={model.relations} boxes={boxes}
            transform={transform} onTransformChange={setTransform} onMoveTable={handleMoveTable}
            selectedKey={selectedKey} onSelect={setSelectedKey} onOpenTable={handleOpenTable} hideSchema={hideSchema}
            svgRef={svgRef} />
        )}
      </div>
    </div>
  );
}
