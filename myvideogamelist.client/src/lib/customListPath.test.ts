import { describe, expect, it } from 'vitest';
import { customListPath, listSlug, ownListPath } from '@/lib/customListPath';

const OWNER = { publicId: 'b4kz9q2mxw7c', userName: 'ChronosSF' };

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
        expect(customListPath(OWNER, { listId: 'q9bdkhz2mx7c', name: '🎮' })).toBe('/u/b4kz9q2mxw7c/ChronosSF/lists/q9bdkhz2mx7c');
    });

    it('is cut short at a word, never mid-hyphen', () => {
        const slug = listSlug('word '.repeat(40));
        expect(slug.length).toBeLessThanOrEqual(60);
        expect(slug.endsWith('-')).toBe(false);
    });
});

describe('customListPath', () => {
    it('lives under its owner\'s profile address, the ids looked up and the names for people', () => {
        expect(customListPath(OWNER, { listId: 'q9bdkhz2mx7c', name: 'Co-op worth finishing' }))
            .toBe('/u/b4kz9q2mxw7c/ChronosSF/lists/q9bdkhz2mx7c/co-op-worth-finishing');
    });

    it('encodes a name in another script, so the address is one a browser sends as it is', () => {
        expect(customListPath(OWNER, { listId: 'q9bdkhz2mx7c', name: 'Игры' }))
            .toBe(`/u/b4kz9q2mxw7c/ChronosSF/lists/q9bdkhz2mx7c/${encodeURIComponent('игры')}`);
    });

    it('sends the owner to an editor nothing keeps', () => {
        expect(ownListPath('q9bdkhz2mx7c')).toBe('/lists/own/q9bdkhz2mx7c');
    });
});
