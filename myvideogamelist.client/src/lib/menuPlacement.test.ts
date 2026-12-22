import { describe, expect, it } from 'vitest';
import { fixedPlaceBeside } from '@/lib/menuPlacement';

/** A button at this place on jsdom's 1024 by 768 screen. */
function buttonAt(top: number, left = 100): HTMLElement {
    const button = document.createElement('button');
    button.getBoundingClientRect = () => ({
        top, bottom: top + 40, left, right: left + 40, width: 40, height: 40, x: left, y: top, toJSON: () => ({}),
    });
    return button;
}

describe('fixedPlaceBeside', () => {
    it('opens under its button where the whole panel fits there', () => {
        expect(fixedPlaceBeside(buttonAt(100))).toEqual({ left: 100, top: 148, maxBlockSize: 'min(20rem, 604px)' });
    });

    it('opens above its button near the bottom of the screen, no taller than the room there', () => {
        expect(fixedPlaceBeside(buttonAt(700))).toEqual({ left: 100, bottom: 76, maxBlockSize: 'min(20rem, 676px)' });
    });

    it('stays under its button on a short screen with more room below than above, and scrolls there', () => {
        const height = window.innerHeight;
        window.innerHeight = 400;
        try {
            expect(fixedPlaceBeside(buttonAt(150))).toEqual({ left: 100, top: 198, maxBlockSize: 'min(20rem, 186px)' });
        } finally {
            window.innerHeight = height;
        }
    });
});
