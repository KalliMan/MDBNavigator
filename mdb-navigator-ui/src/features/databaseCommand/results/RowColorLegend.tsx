import { LuCheck, LuX } from 'react-icons/lu';
import { ColoredValue, leastUsedColor, ROW_COLOR_NAMES, RowColoring, rowMarkColor } from '../../../ui/dataGrid/rowColors';
import Popover from '../../../ui/common/Popover';
import Dropdown from '../../../ui/dropdown/Dropdown';

interface Props {
  // The column that colors the rows.
  columnName: string;
  coloring: RowColoring;
  // A color from 0 to 7, or null for none.
  onColorChange: (value: string, color: number | null) => void;
  onStop: () => void;
  // Called when the button just used is about to go away, and the keyboard focus with it.
  onFocusLost: () => void;
}

// A longer value is cut on its legend button; the tooltip has all of it.
const MAX_VALUE_LENGTH = 24;
// How many of the other values "+ N more" offers.
const MAX_OTHERS = 200;
// Enough to fill an option's line, which CSS cuts; a value can be megabytes long.
const MAX_OPTION_LENGTH = 200;

const formatCount = (count: number) => count.toLocaleString('en-US');

// An empty text would leave a button or an option without anything to read.
const named = (value: string) => value || '(empty)';

const cut = (value: string, length: number) => (value.length > length ? `${value.slice(0, length)}…` : value);

function Square({ color }: { color: number | null }) {
  return (
    <span
      className={`size-2.5 flex-none rounded-[2px] ${color === null ? 'border border-fg-muted' : ''}`}
      style={color === null ? undefined : { backgroundColor: rowMarkColor(color) }}
      aria-hidden="true"
    />
  );
}

function ValueButton({ value, onColorChange }: { value: ColoredValue; onColorChange: Props['onColorChange'] }) {
  const { text, count, color } = value;
  const shortText = cut(named(text), MAX_VALUE_LENGTH);
  // The square alone doesn't tell the color to everyone: the button's name says it in words.
  const colorName = color === null ? 'no color' : ROW_COLOR_NAMES[color];

  return (
    <Popover
      ariaLabel={`Color for ${shortText}`}
      triggerLabel={`${named(text)}, ${formatCount(count)} ${count === 1 ? 'row' : 'rows'}, ${colorName}`}
      title={named(text)}
      triggerClassName="flex h-6 flex-none items-center gap-1.5 rounded-[3px] border border-transparent px-1.5 cursor-pointer hover:bg-hover aria-expanded:border-accent"
      placement="below"
      trigger={
        <>
          <Square color={color} />
          <span className="whitespace-nowrap text-fg">{shortText}</span>
          {/* The space isn't drawn in a flex row. Without it the visible text reads "R9", which isn't in the button's name. */}
          {' '}
          <span className="text-fg-muted">{formatCount(count)}</span>
        </>
      }
    >
      {close => {
        const pick = (next: number | null) => {
          close();
          onColorChange(text, next);
        };
        return (
          <div className="px-3 py-1.5 text-xs">
            <div className="mb-2">Color for {shortText}</div>
            <div className="flex items-center gap-1.5">
              {ROW_COLOR_NAMES.map((name, index) => (
                <button
                  key={name}
                  type="button"
                  aria-label={name}
                  title={name}
                  aria-pressed={color === index}
                  onClick={() => pick(index)}
                  className="flex size-6 flex-none items-center justify-center rounded-[3px] cursor-pointer aria-pressed:ring-2 aria-pressed:ring-fg"
                  style={{ backgroundColor: rowMarkColor(index) }}
                >
                  {/* The canvas color: white on the light theme's dark marks, dark on the dark theme's light ones. */}
                  {color === index && <LuCheck size={14} className="text-canvas" aria-hidden="true" />}
                </button>
              ))}
              <button
                type="button"
                aria-pressed={color === null}
                onClick={() => pick(null)}
                className="h-6 rounded-[3px] border border-line px-2 cursor-pointer hover:bg-hover aria-pressed:border-accent aria-pressed:bg-selected aria-pressed:text-on-selected"
              >
                None
              </button>
            </div>
          </div>
        );
      }}
    </Popover>
  );
}

// What the row colors stand for, in the result's toolbar: a button per value that has a color (or was set to None),
// the other values behind "+ N more", and a button that stops the coloring.
export default function RowColorLegend({ columnName, coloring, onColorChange, onStop, onFocusLost }: Props) {
  const { legend, others } = coloring;

  function addValue(text: string) {
    onColorChange(text, leastUsedColor(legend));
    // The last of the others: "+ 1 more" goes.
    if (others.length === 1) {
      onFocusLost();
    }
  }

  function stop() {
    onStop();
    onFocusLost();
  }

  return (
    <div
      role="group"
      aria-label={`Row colors by ${columnName}`}
      // py-px: with the 28px "+ N more" button a line still fits the toolbar's own height.
      className="flex min-h-[31px] min-w-0 flex-wrap pl-1 content-center items-center gap-1 py-px"
    >
      <span className="max-w-40 truncate text-fg-muted" title={columnName}>{columnName}:</span>
      {legend.map(value => <ValueButton key={value.text} value={value} onColorChange={onColorChange} />)}
      {others.length > 0 && (
        <Dropdown
          ariaLabel="Color another value"
          heading="Color another value"
          label={`+ ${formatCount(others.length)} more`}
          filterPlaceholder="Filter values"
          minWidth={220}
          onSelect={addValue}
          options={others.slice(0, MAX_OTHERS).map(({ text, count }) => ({
            key: text,
            filterText: named(text),
            content: (
              <span className="flex items-center justify-between gap-6">
                <span className="max-w-80 truncate">{cut(named(text), MAX_OPTION_LENGTH)}</span>
                <span className="text-xs text-fg-muted">{formatCount(count)}</span>
              </span>
            ),
          }))}
          footer={others.length > MAX_OTHERS
            ? () => <div className="px-3 py-1.5 text-xs text-fg-muted">The {MAX_OTHERS} most common values.</div>
            : undefined}
        />
      )}
      <button
        type="button"
        aria-label="Stop coloring rows"
        title="Stop coloring rows"
        onClick={stop}
        className="flex size-6 flex-none items-center justify-center rounded-[3px] text-fg-muted cursor-pointer hover:bg-hover hover:text-fg"
      >
        <LuX size={13} aria-hidden="true" />
      </button>
    </div>
  );
}
