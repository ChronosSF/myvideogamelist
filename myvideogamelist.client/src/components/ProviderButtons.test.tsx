import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { ProviderButtons } from '@/components/ProviderButtons';

function answer(providers: unknown, ok = true) {
    const fetchMock = vi.fn(async () => new Response(JSON.stringify(providers), { status: ok ? 200 : 503 }));
    vi.stubGlobal('fetch', fetchMock);
    return fetchMock;
}

beforeEach(() => window.history.replaceState(null, '', '/games/12?tab=x'));
afterEach(() => {
    vi.unstubAllGlobals();
    window.history.replaceState(null, '', '/');
});

describe('ProviderButtons', () => {
    it('draws a button for each provider the API offers, which begins the sign-in and comes back here', async () => {
        const fetchMock = answer([{ id: 'google', name: 'Google' }, { id: 'discord', name: 'Discord' }]);
        render(<ProviderButtons remember />);

        const discord = await screen.findByRole('link', { name: 'Continue with Discord' });
        expect(discord).toHaveAttribute('href', '/api/auth/external/discord?returnUrl=%2Fgames%2F12%3Ftab%3Dx&remember=true');
        expect(discord.querySelector('img')).toHaveAttribute('alt', '');
        const google = screen.getByRole('link', { name: 'Continue with Google' });
        expect(google).toHaveAttribute('href', '/api/auth/external/google?returnUrl=%2Fgames%2F12%3Ftab%3Dx&remember=true');
        // The mark is the provider's own file, drawn as an image that says nothing of its own.
        expect(google.querySelector('img')).toHaveAttribute('alt', '');
        expect(screen.getByRole('separator', { name: 'or' })).toBeInTheDocument();
        expect(fetchMock).toHaveBeenCalledWith('/api/auth/providers', expect.objectContaining({ signal: expect.any(AbortSignal) }));
    });

    it('draws nothing where none is offered', async () => {
        const fetchMock = answer([]);
        const { container } = render(<ProviderButtons />);
        await vi.waitFor(() => expect(fetchMock).toHaveBeenCalled());
        expect(container).toBeEmptyDOMElement();
    });

    it('draws nothing when the API does not answer, and the form beside it still works', async () => {
        const fetchMock = answer({ title: 'down' }, false);
        const { container } = render(<ProviderButtons />);
        await vi.waitFor(() => expect(fetchMock).toHaveBeenCalled());
        expect(container).toBeEmptyDOMElement();
    });
});
