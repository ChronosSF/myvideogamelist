import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SignInMethodsCard } from '@/components/SignInMethodsCard';
import { REQUEST_HEADER } from '@/lib/api';
import type { AuthContextValue } from '@/contexts/AuthContext';
import type { SignInMethods } from '@/types/auth';
import { userProfile } from '@/test/factories';

const requestPasswordReset = vi.fn(async (_address: string) => {});
const auth = { requestPasswordReset } as unknown as AuthContextValue;
vi.mock('@/hooks/useAuth', () => ({ useAuth: () => auth }));

const user = userProfile({ id: 'u1', email: 'someone@example.com', hasPassword: false });

function answer(...bodies: { status: number; body?: SignInMethods | { message: string } }[]) {
    const fetchMock = vi.fn(async (_input: RequestInfo | URL, _init?: RequestInit) => {
        const next = bodies.shift();
        if (next === undefined) throw new Error('unexpected fetch');
        return new Response(next.body === undefined ? null : JSON.stringify(next.body), { status: next.status });
    });
    vi.stubGlobal('fetch', fetchMock);
    return fetchMock;
}

const GOOGLE_ONLY: SignInMethods = { hasPassword: false, providers: [{ id: 'google', name: 'Google', linked: true }] };

beforeEach(() => requestPasswordReset.mockReset().mockResolvedValue(undefined));
afterEach(() => vi.unstubAllGlobals());

describe('SignInMethodsCard', () => {
    it('shows nothing for an account with a password where no provider is offered', async () => {
        const fetchMock = answer({ status: 200, body: { hasPassword: true, providers: [] } });
        const { container } = render(<SignInMethodsCard user={user} />);
        await waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/user/sign-in', expect.anything()));
        expect(container).toBeEmptyDOMElement();
    });

    it('offers the link that sets a password to an account with none, and no way to take its only provider off', async () => {
        answer({ status: 200, body: GOOGLE_ONLY });
        const actor = userEvent.setup();
        render(<SignInMethodsCard user={user} />);

        expect(await screen.findByText('Linked: it signs you in to this account.')).toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'Take Google off' })).not.toBeInTheDocument();

        await actor.click(screen.getByRole('button', { name: 'Email me a link' }));
        expect(requestPasswordReset).toHaveBeenCalledWith('someone@example.com');
        expect(await screen.findByRole('status')).toHaveTextContent('A link to set one is on its way to someone@example.com.');
    });

    it('takes a provider off an account with a password, through the write guard', async () => {
        const fetchMock = answer(
            { status: 200, body: { hasPassword: true, providers: [{ id: 'google', name: 'Google', linked: true }] } },
            { status: 200, body: { hasPassword: true, providers: [{ id: 'google', name: 'Google', linked: false }] } },
        );
        const actor = userEvent.setup();
        render(<SignInMethodsCard user={user} />);

        await actor.click(await screen.findByRole('button', { name: 'Take Google off' }));

        expect(await screen.findByText(/Not linked\./)).toBeInTheDocument();
        const [path, init] = fetchMock.mock.calls[1];
        expect(path).toBe('/api/user/sign-in/google');
        expect(init?.method).toBe('DELETE');
        expect(new Headers(init?.headers).get(REQUEST_HEADER)).not.toBeNull();
    });

    it("shows the API's sentence when it refuses", async () => {
        answer(
            { status: 200, body: { hasPassword: true, providers: [{ id: 'google', name: 'Google', linked: true }] } },
            { status: 409, body: { message: 'Google is the only way you sign in. Set a password first.' } },
        );
        const actor = userEvent.setup();
        render(<SignInMethodsCard user={user} />);

        await actor.click(await screen.findByRole('button', { name: 'Take Google off' }));
        expect(await screen.findByRole('alert')).toHaveTextContent('Google is the only way you sign in.');
    });

    it('says so when it cannot read how the account signs in, and reads again on Try again', async () => {
        answer({ status: 503 }, { status: 200, body: GOOGLE_ONLY });
        const actor = userEvent.setup();
        render(<SignInMethodsCard user={user} />);

        expect(await screen.findByText('We could not read how you sign in just now')).toBeInTheDocument();
        await actor.click(screen.getByRole('button', { name: 'Try again' }));
        expect(await screen.findByText('Linked: it signs you in to this account.')).toBeInTheDocument();
    });
});
