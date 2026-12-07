import { describe, expect, it } from 'vitest';
import { customListPath, listSlug, ownListPath } from '@/lib/customListPath';

describe('listSlug', () => {
    it('is lower case, with every run of anything but letters and digits one hyphen and none at the ends', () => {
        expect(listSlug('  Co-op games: worth finishing, together!  ')).toBe('co-op-games-worth-finishing-together');
    });

    it('takes accents off and keeps letters of every script', () => {
        expect(listSlug('Café crawl')).toBe('cafe-crawl');
        expect(listSlug('Лучшие игры')).toBe('лучшие-игры');
    });

    it('is empty for a name with no letter or digit, so the address ends at the id', () => {
        expect(listSlug('🎮 🎮')).toBe('');
        expect(customListPath({ listId: 'q9bdkhz2mx7c', name: '🎮' })).toBe('/list/q9bdkhz2mx7c');
    });

    it('is cut short at a word, never mid-hyphen', () => {
        const slug = listSlug('word '.repeat(40));
        expect(slug.length).toBeLessThanOrEqual(60);
        expect(slug.endsWith('-')).toBe(false);
    });

    it('is cut between letters outside the basic plane, never through one, so its address can be built', () => {
        // Within the server's 80 UTF-16 units; 60 units in, a cut by units would split the 29th of these.
        const name = `ab ${'\u{20000}'.repeat(38)}`;

        expect(Array.from(listSlug(name))).toHaveLength(41);
        expect(() => customListPath({ listId: 'q9bdkhz2mx7c', name })).not.toThrow();
    });
});

describe('customListPath', () => {
    it('is short and its own, the id looked up and the name for people (ADR 0117)', () => {
        expect(customListPath({ listId: 'q9bdkhz2mx7c', name: 'Co-op worth finishing' }))
            .toBe('/list/q9bdkhz2mx7c/co-op-worth-finishing');
    });

    it('is never under /lists, which the edge passes through uncached', () => {
        expect(customListPath({ listId: 'q9bdkhz2mx7c', name: 'Co-op' }).startsWith('/lists')).toBe(false);
    });

    it('encodes a name in another script, so the address is one a browser sends as it is', () => {
        expect(customListPath({ listId: 'q9bdkhz2mx7c', name: 'Игры' }))
            .toBe(`/list/q9bdkhz2mx7c/${encodeURIComponent('игры')}`);
    });

    it('sends the owner to an editor nothing keeps', () => {
        expect(ownListPath('q9bdkhz2mx7c')).toBe('/lists/own/q9bdkhz2mx7c');
    });
});
