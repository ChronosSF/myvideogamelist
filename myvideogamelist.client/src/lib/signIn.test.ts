import { describe, expect, it } from 'vitest';
import { failureIn, isLocalPath, providerStart } from '@/lib/signIn';

describe('providerStart', () => {
    it('sends the browser to the API with where to come back to and whether to stay', () => {
        expect(providerStart('google', '/lists', '?list=finished', true))
            .toBe('/api/auth/external/google?returnUrl=%2Flists%3Flist%3Dfinished&remember=true');
    });

    it.each(['/confirm-email', '/reset-password', '/continue-sign-in'])('comes back home rather than to %s', page => {
        expect(providerStart('google', page, '', false)).toBe('/api/auth/external/google?returnUrl=%2F&remember=false');
    });
});

describe('failureIn', () => {
    it.each(['cancelled', 'unavailable', 'failed', 'expired', 'not-offered'])('reads #error=%s', failure => {
        expect(failureIn(`#error=${failure}`)).toBe(failure);
    });

    it.each(['', '#', '#error=', '#error=anything', '#user=x&token=y'])('reads no failure from %j', fragment => {
        expect(failureIn(fragment)).toBeNull();
    });
});

describe('isLocalPath', () => {
    it.each(['/', '/lists?list=finished', '/games/12#reviews'])('takes %s', path => expect(isLocalPath(path)).toBe(true));
    it.each(['', 'lists', '//evil.example/', String.raw`/\evil.example/`,'https://evil.example/', null, 7])('refuses %j', path =>
        expect(isLocalPath(path)).toBe(false));
});
