// Class strings of the start page. It is larger than the app itself: it is read, not worked in, so buttonClass (36 px at
// most) isn't used.

// The focus outline of buttonBase (ui/common/controlStyles.ts).
const focusOutline = 'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-accent';

// The two large buttons, without their colours.
const largeLink = 'inline-flex min-h-[52px] items-center justify-center rounded px-[26px] text-lg font-semibold';

export const primaryLink = `${largeLink} bg-accent text-on-accent hover:bg-accent-hover ${focusOutline}`;
export const secondaryLink = `${largeLink} border border-fg-faint bg-canvas text-fg hover:bg-hover ${focusOutline}`;

export const textLink = `inline-flex min-h-11 items-center hover:underline ${focusOutline}`;

export const container = 'mx-auto w-full max-w-[1240px] px-5';
