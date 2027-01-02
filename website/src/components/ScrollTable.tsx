import { focusOutline } from './startPageStyles';

interface ScrollTableProps {
  label: string;      // what the table shows, said by screen readers
  minWidth: string;   // a whole class, e.g. "min-w-[1040px]": Tailwind sees only whole names in the source
}

// A table that is wider than a phone: it scrolls sideways in a box of its own, so the page doesn't.
// data-scroll-table tells tools/a11y-scan/check-website.mjs that what is in here is meant to be wider than the window.
export default function ScrollTable({ label, minWidth, children }: React.PropsWithChildren<ScrollTableProps>) {
  return (
    <div
      role="region"
      aria-label={label}
      // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex -- a scrollable table: focusable so the keyboard can scroll it
      tabIndex={0}
      data-scroll-table
      className={'overflow-x-auto ' + focusOutline}
    >
      <table className={'w-full border-separate border-spacing-0 overflow-clip rounded-md border border-line text-left text-base ' + minWidth}>
        {children}
      </table>
    </div>
  );
}
