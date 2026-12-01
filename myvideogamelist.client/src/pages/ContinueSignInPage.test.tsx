import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import ContinueSignInPage, { headers, meta } from '@/pages/ContinueSignInPage';
import { REQUEST_HEADER } from '@/lib/api';
import type { AuthContextValue } from '@/contexts/AuthContext';
import type { AuthDialogContextValue } from '@/contexts/AuthDialogContext';
import type { ExternalPending } from '@/types/auth';

/** One module-level object, never a fresh literal per render (see the other page tests). */
const auth: AuthContextValue = {
    user: null,
    loading: false,
    login: vi.fn(async () => {}),
    register: vi.fn(async () => ({ emailSent: true })),
    resendConfirmation: vi.fn(async () => {}),
    confirmEmail: vi.fn(async () => {}),
    requestPasswordReset: vi.fn(async () => {}),
    resetPassword: vi.fn(async () => {}),
    logout: vi.fn(async () => {}),
    updateUserName: vi.fn(async () => {}),
    updateProfileVisibility: vi.fn(async () => {}),
    updateProfileDetails: vi.fn(async () => {}),
    updateLook: vi.fn(async () => {}),
    deleteAccount: vi.fn(async () => {}),
};
const dialog: AuthDialogContextValue = { open: vi.fn() };

vi.mock('@/hooks/useAuth', () => ({ useAuth: () => auth }));
vi.mock('@/hooks/useAuthDialog', () => ({ useAuthDialog: () => dialog }));

const { loadPage } = vi.hoisted(() => ({ loadPage: vi.fn() }));
vi.mock('@/lib/signIn', async importOriginal => ({ ...await importOriginal<typeof import('@/lib/signIn')>(), loadPage }));

const PENDING: ExternalPending = {
    provider: 'google',
    providerName: 'Google',
    email: 'someone@example.com',
    step: 'choose-name',
    otherProviders: [],
};

type Answer = { status: number; body?: unknown };

/** The API, answering each path from a queue of its own, and recording every request. */
function api(answers: Record<string, Answer[]>) {
    const fetchMock = vi.fn(async (input: RequestInfo | URL, _init?: RequestInit) => {
        const path = String(input);
        const next = answers[path]?.shift();
        if (next === undefined) throw new Error(`unexpected fetch: ${path}`);
        return new Response(next.body === undefined ? null : JSON.stringify(next.body), { status: next.status });
    });
    vi.stubGlobal('fetch', fetchMock);
    return fetchMock;
}

function openAt(fragment = '') {
    window.history.replaceState(null, '', `/continue-sign-in${fragment}`);
    render(<ContinueSignInPage />);
}

beforeEach(() => {
    loadPage.mockReset();
    vi.mocked(dialog.open).mockReset();
    vi.mocked(auth.requestPasswordReset).mockReset().mockResolvedValue(undefined);
});

afterEach(() => {
    vi.unstubAllGlobals();
    window.history.replaceState(null, '', '/');
});

describe('ContinueSignInPage', () => {
    it('is never cached or indexed', () => {
        expect(headers()['Cache-Control']).toBe('private, no-store');
        expect(meta()).toContainEqual(expect.objectContaining({ name: 'robots', content: 'noindex' }));
    });

    it.each([
        ['cancelled', 'You cancelled signing in'],
        ['unavailable', 'We could not reach the sign-in service'],
        ['failed', 'That sign-in did not finish'],
        ['expired', 'We no longer have your sign-in'],
        ['not-offered', 'That way of signing in is not available'],
    ])('says what #error=%s means, asks the API nothing, and offers the sign-in', async (failure, title) => {
        const fetchMock = api({});
        const actor = userEvent.setup();
        openAt(`#error=${failure}`);

        expect(await screen.findByRole('heading', { name: title })).toBeInTheDocument();
        await actor.click(screen.getByRole('button', { name: 'Sign in' }));
        expect(dialog.open).toHaveBeenCalledWith('login');
        expect(fetchMock).not.toHaveBeenCalled();
    });

    it('says the sign-in is gone when this browser holds none', async () => {
        api({ '/api/auth/external/pending': [{ status: 204 }] });
        openAt();
        expect(await screen.findByRole('heading', { name: 'We no longer have your sign-in' })).toBeInTheDocument();
    });

    it('makes the account under the name chosen, through the write guard, and loads the page the reader left', async () => {
        const fetchMock = api({
            '/api/auth/external/pending': [{ status: 200, body: PENDING }],
            '/api/auth/external/account': [{ status: 200, body: { profile: {}, returnUrl: '/lists' } }],
        });
        const actor = userEvent.setup();
        openAt();

        expect(await screen.findByRole('heading', { name: 'Choose your username' })).toBeInTheDocument();
        expect(screen.getByText('someone@example.com')).toBeInTheDocument();
        await actor.type(screen.getByLabelText('Username'), 'new_player');
        await actor.click(screen.getByRole('button', { name: 'Create account' }));

        await waitFor(() => expect(loadPage).toHaveBeenCalledWith('/lists'));
        const [, init] = fetchMock.mock.calls.find(([path]) => path === '/api/auth/external/account')!;
        expect(init?.method).toBe('POST');
        expect(new Headers(init?.headers).get(REQUEST_HEADER)).not.toBeNull();
        expect(JSON.parse(String(init?.body))).toEqual({ userName: 'new_player' });
    });

    it('refuses a name the policy refuses without asking the API', async () => {
        const fetchMock = api({ '/api/auth/external/pending': [{ status: 200, body: PENDING }] });
        const actor = userEvent.setup();
        openAt();

        await actor.type(await screen.findByLabelText('Username'), 'a');
        await actor.click(screen.getByRole('button', { name: 'Create account' }));

        expect(await screen.findByRole('alert')).toBeInTheDocument();
        expect(fetchMock).toHaveBeenCalledTimes(1);
    });

    it("shows the API's sentences for a name it refuses, and keeps the form", async () => {
        api({
            '/api/auth/external/pending': [{ status: 200, body: PENDING }],
            '/api/auth/external/account': [{
                status: 400,
                body: { title: 'One or more validation errors occurred.', errors: { UserName: ["Username 'taken_name' is already taken."] } },
            }],
        });
        const actor = userEvent.setup();
        openAt();

        await actor.type(await screen.findByLabelText('Username'), 'taken_name');
        await actor.click(screen.getByRole('button', { name: 'Create account' }));

        expect(await screen.findByRole('alert')).toHaveTextContent("Username 'taken_name' is already taken.");
        expect(screen.getByRole('button', { name: 'Create account' })).toBeEnabled();
        expect(loadPage).not.toHaveBeenCalled();
    });

    it('reads the step again, and says why, when the API says it has moved', async () => {
        api({
            '/api/auth/external/pending': [
                { status: 200, body: PENDING },
                { status: 200, body: { ...PENDING, step: 'password' } },
            ],
            '/api/auth/external/account': [{
                status: 409,
                body: { message: 'Something changed while you were here. Here is where things stand now.', step: 'password' },
            }],
        });
        const actor = userEvent.setup();
        openAt();

        await actor.type(await screen.findByLabelText('Username'), 'new_player');
        await actor.click(screen.getByRole('button', { name: 'Create account' }));

        expect(await screen.findByRole('heading', { name: 'Link Google to your account' })).toBeInTheDocument();
        expect(screen.getByRole('status')).toHaveTextContent('Something changed while you were here.');
    });

    it('links with the password of the account the address belongs to', async () => {
        const fetchMock = api({
            '/api/auth/external/pending': [{ status: 200, body: { ...PENDING, step: 'password' } }],
            '/api/auth/external/link': [
                { status: 401, body: { message: "That password is not this account's." } },
                { status: 200, body: { profile: {}, returnUrl: '/games/12' } },
            ],
        });
        const actor = userEvent.setup();
        openAt();

        await actor.type(await screen.findByLabelText('Password'), 'wrong-one-1');
        await actor.click(screen.getByRole('button', { name: 'Link Google' }));
        expect(await screen.findByRole('alert')).toHaveTextContent("That password is not this account's.");

        await actor.clear(screen.getByLabelText('Password'));
        await actor.type(screen.getByLabelText('Password'), 'right-one-1');
        await actor.click(screen.getByRole('button', { name: 'Link Google' }));
        await waitFor(() => expect(loadPage).toHaveBeenCalledWith('/games/12'));

        const sent = fetchMock.mock.calls.filter(([path]) => path === '/api/auth/external/link').map(([, init]) => JSON.parse(String(init?.body)));
        expect(sent).toEqual([{ password: 'wrong-one-1' }, { password: 'right-one-1' }]);
    });

    it('offers the reset link for an account that never confirmed the address, and links nothing', async () => {
        api({ '/api/auth/external/pending': [{ status: 200, body: { ...PENDING, step: 'unconfirmed' } }] });
        const actor = userEvent.setup();
        openAt();

        await actor.click(await screen.findByRole('button', { name: 'Email me the link' }));

        expect(auth.requestPasswordReset).toHaveBeenCalledWith('someone@example.com');
        expect(await screen.findByRole('status')).toHaveTextContent('The link is on its way to someone@example.com.');
    });

    it.each([
        ['no-address', 'Google did not give us an address', 'Sign up', 'signup'],
        ['linked-elsewhere', 'Another Google account is linked', 'Sign in', 'login'],
        ['other-method', 'You sign in another way', 'Sign in', 'login'],
    ] as const)('ends a %s step with the way on, forgetting the answer first', async (step, title, button, opened) => {
        // Read, and then forgotten, at the same address.
        const fetchMock = api({
            '/api/auth/external/pending': [
                { status: 200, body: { ...PENDING, step, otherProviders: ['Facebook'] } },
                { status: 204 },
            ],
        });
        const actor = userEvent.setup();
        openAt();

        expect(await screen.findByRole('heading', { name: title })).toBeInTheDocument();
        await actor.click(screen.getByRole('button', { name: button }));

        await waitFor(() => expect(dialog.open).toHaveBeenCalledWith(opened));
        expect(fetchMock).toHaveBeenLastCalledWith('/api/auth/external/pending', expect.objectContaining({ method: 'DELETE' }));
    });
});
