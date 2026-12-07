import type { KeyboardEvent } from 'react';

/**
 * The arrow keys, Home and End among a menu's items, as WAI-ARIA's menu button pattern has them: down and up
 * go round, Home and End go to the ends. Every item is out of the tab order (`tabIndex={-1}`), so Tab leaves
 * the menu, which its owner closes. Answers whether the key moved the focus, which it then has handled.
 */
export function moveMenuFocus(event: KeyboardEvent, menu: HTMLElement | null): boolean {
    if (menu === null) return false;
    const items = Array.from(menu.querySelectorAll<HTMLElement>('[role="menuitem"]'));
    if (items.length === 0) return false;

    const at = items.indexOf(event.target as HTMLElement);
    const next = event.key === 'ArrowDown' ? (at + 1) % items.length
        : event.key === 'ArrowUp' ? (at <= 0 ? items.length - 1 : at - 1)
            : event.key === 'Home' ? 0
                : event.key === 'End' ? items.length - 1
                    : -1;
    if (next === -1) return false;

    event.preventDefault();
    items[next].focus();
    return true;
}
