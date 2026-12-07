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
