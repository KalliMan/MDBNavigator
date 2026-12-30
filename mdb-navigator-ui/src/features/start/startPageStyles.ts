// Class strings that several parts of the start page share. The page is larger than the app itself: it is read, not
// worked in, so buttonClass (36 px at most) isn't used.

// The focus outline of buttonBase (ui/common/controlStyles.ts), and its white twin for the coloured panels.
export const focusOutline = 'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-accent';
export const focusOutlineOnPanel = 'focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-white';

// The two large buttons of the first section, without their focus outline and colours.
export const largeLink = 'inline-flex min-h-[52px] items-center justify-center rounded px-[26px] text-lg font-semibold';

export const primaryLink = `${largeLink} bg-accent text-on-accent hover:bg-accent-hover ${focusOutline}`;
export const secondaryLink = `${largeLink} border border-fg-faint bg-canvas text-fg hover:bg-hover ${focusOutline}`;

export const textLink = `inline-flex min-h-11 items-center hover:underline ${focusOutline}`;

export const sectionHeading = 'text-balance text-[clamp(28px,3vw,38px)] font-bold leading-[1.12] tracking-[-0.015em]';

export const container = 'mx-auto w-full max-w-[1240px] px-5';
