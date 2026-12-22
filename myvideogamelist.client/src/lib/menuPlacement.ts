import type { CSSProperties } from 'react';

/**
 * Whether a dropdown of ours should open from its button's right edge rather than its left: when a panel as
 * wide as the widest `menu-panel` (20rem, or the screen less its gutters) would run off the right of the
 * screen from the button's left edge, and there is more room the other way. Asked as the panel opens, in the
 * press that opens it, never while drawing, since it reads the page's layout.
 */
export function opensFromEnd(button: HTMLElement): boolean {
    const rect = button.getBoundingClientRect();
    const rem = parseFloat(getComputedStyle(document.documentElement).fontSize) || 16;
    const width = Math.min(20 * rem, window.innerWidth - 2 * rem);
    const roomRight = window.innerWidth - rem - rect.left;
    const roomLeft = rect.right - rem;
    return width > roomRight && roomLeft > roomRight;
}

/** Between a fixed panel and its button, and between the panel and the screen's edge, in pixels. */
const GAP = 8;
const GUTTER = 16;

/**
 * Where a `menu-panel` drawn `fixed` goes beside its button, for a panel that cannot be drawn inside the box that
 * holds its button because that box clips it: under the button whenever its 20rem fit there, otherwise on
 * whichever side has more room, as a select's list opens, and never taller than the room on that side, where it
 * scrolls instead, so that no row is ever out of reach off the screen. Asked as the panel opens and as the page
 * moves under it, never while drawing, since it reads the page's layout.
 */
export function fixedPlaceBeside(button: HTMLElement): CSSProperties {
    const rect = button.getBoundingClientRect();
    const rem = parseFloat(getComputedStyle(document.documentElement).fontSize) || 16;
    const across = opensFromEnd(button) ? { right: window.innerWidth - rect.right } : { left: rect.left };
    const below = window.innerHeight - rect.bottom - GAP - GUTTER;
    const above = rect.top - GAP - GUTTER;
    return below >= 20 * rem || below >= above
        ? { ...across, top: rect.bottom + GAP, maxBlockSize: `min(20rem, ${Math.max(below, 0)}px)` }
        : { ...across, bottom: window.innerHeight - rect.top + GAP, maxBlockSize: `min(20rem, ${Math.max(above, 0)}px)` };
}
