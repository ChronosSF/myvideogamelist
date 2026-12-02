import { type ReactNode, useEffect, useState } from 'react';
import { ErrorState } from '@/components/ErrorState';
import { LoadingState } from '@/components/LoadingState';
import { PageHeader } from '@/components/PageHeader';
import { SkeletonLine } from '@/components/SkeletonLine';
import { StillNothing } from '@/components/StillNothing';
import { useAuth } from '@/hooks/useAuth';
import { useAuthDialog } from '@/hooks/useAuthDialog';
import { useFragment } from '@/lib/accountLink';
import { apiFetch, bodyOf, everyMessageIn, messageIn } from '@/lib/api';
import { PRIVATE_NO_STORE } from '@/lib/cache';
import { failureIn, loadPage, type SignInFailure } from '@/lib/signIn';
import { NOINDEX } from '@/lib/seo';
import {
    USERNAME_MAX_LENGTH,
    USERNAME_MIN_LENGTH,
    userNameProblem,
    type ExternalPending,
    type ExternalStep,
} from '@/types/auth';
import '@/components/LoginDialog.css';

/** One person's sign-in, so never cacheable. Declared rather than inherited from the root. */
export function headers() {
    return { 'Cache-Control': PRIVATE_NO_STORE };
}

export function meta() {
    return [
        { title: 'Finish signing in - MyVideoGameList' },
        { name: 'description', content: 'Finish signing in to MyVideoGameList.' },
        NOINDEX,
    ];
}

const FAILURES: Readonly<Record<SignInFailure, { title: string; text: string }>> = {
    cancelled: {
        title: 'You cancelled signing in',
        text: 'Nothing was shared with us, and nothing changed. You can sign in another way, or try again.',
    },
    unavailable: {
        title: 'We could not reach the sign-in service',
        text: 'It did not answer just now. Please try again in a moment.',
    },
    failed: {
        title: 'That sign-in did not finish',
        text: 'It may have taken too long, or been finished in another browser. Please start again.',
    },
    expired: {
        title: 'We no longer have your sign-in',
        text: 'That took too long, or it finished in another tab. Please start again.',
    },
    'not-offered': {
        title: 'That way of signing in is not available',
        text: 'Sign in with your email address, or another way offered in the sign-in dialog.',
    },
};

/** What the API said of this browser's sign-in: a step, none at all, or nothing, because it was not reached. */
type Load =
    | { kind: 'loading' }
    | { kind: 'pending'; pending: ExternalPending }
    | { kind: 'none' }
    | { kind: 'unreachable' };

/**
 * Where a sign-in through a provider ends when it needs the reader before it can finish, and where each of its
 * failures is said (ADR 0113).
 *
 * The API sends the browser here, back from the provider. What it asks is read from the API, which reads the
 * provider's answer this browser holds and the accounts as they are now, so a reload shows what is true at the
 * reload. A failure is a word after the `#`, which the page reads once it has hydrated: the edge and every log
 * see the bare path.
 *
 * Each answer that finishes the sign-in sends the browser to where the reader set out from, as a page load, so
 * that everything signed-in on the site starts from the account it now has.
 */
export default function ContinueSignInPage() {
    const fragment = useFragment();
    const failure = fragment === null ? null : failureIn(fragment);
    const [load, setLoad] = useState<Load>({ kind: 'loading' });
    // A step refused because the answer leads somewhere else now: read again, and say why.
    const [round, setRound] = useState(0);
    const [notice, setNotice] = useState<string | null>(null);

    const hydrated = fragment !== null;

    useEffect(() => {
        if (!hydrated || failure !== null) return;

        const controller = new AbortController();
        fetch('/api/auth/external/pending', { signal: controller.signal })
            .then(async response => {
                if (response.status === 204) return { kind: 'none' } as const;
                if (!response.ok) return { kind: 'unreachable' } as const;
                return { kind: 'pending', pending: await response.json() as ExternalPending } as const;
            })
            .then(next => {
                if (!controller.signal.aborted) setLoad(next);
            })
            .catch(() => {
                if (!controller.signal.aborted) setLoad({ kind: 'unreachable' });
            });

        return () => controller.abort();
    }, [hydrated, failure, round]);

    const moved = (message: string) => {
        setNotice(message);
        setLoad({ kind: 'loading' });
        setRound(count => count + 1);
    };

    let title = 'Finish signing in';
    let body: ReactNode;

    if (failure !== null) {
        title = FAILURES[failure].title;
        body = <Ended text={FAILURES[failure].text} />;
    } else if (load.kind === 'none' || (load.kind === 'pending' && (load.pending.step === 'expired'
        || load.pending.step === 'sign-in' || load.pending.step === 'link'))) {
        title = FAILURES.expired.title;
        body = <Ended text={FAILURES.expired.text} />;
    } else if (load.kind === 'unreachable') {
        body = (
            <ErrorState title="We could not reach MyVideoGameList" size="section">
                <p>Please try again in a moment.</p>
                <button type="button" className="btn-outline mt-4 px-4 py-2" onClick={() => moved('')}>
                    Try again
                </button>
            </ErrorState>
        );
    } else if (load.kind === 'pending') {
        ({ title, body } = stepView(load.pending, moved));
    } else {
        body = (
            <LoadingState label="Finishing your sign-in…">
                <SkeletonLine width="70%" />
            </LoadingState>
        );
    }

    return (
        <>
            <PageHeader title={title} width="4xl" />
            <div className="max-w-4xl mx-auto px-4 sm:px-6 lg:px-8 py-10">
                <div className="max-w-xl space-y-5">
                    {notice && load.kind === 'pending' && (
                        <p className="text-fg-soft leading-relaxed" role="status">{notice}</p>
                    )}
                    {body}
                </div>
            </div>
        </>
    );
}

/** A sign-in that is over without one: what happened, and the ways on. */
function Ended({ text }: { text: string }) {
    const authDialog = useAuthDialog();
    return (
        <div className="space-y-5">
            <p className="text-fg-soft leading-relaxed">{text}</p>
            <div className="flex flex-wrap gap-3">
                <button type="button" className="btn-primary px-5 py-2.5" onClick={() => authDialog.open('login')}>
                    Sign in
                </button>
                <a href="/" className="btn-outline px-5 py-2.5">Home</a>
            </div>
        </div>
    );
}

/** The step the API says the reader is at: its heading and what it asks. */
function stepView(pending: ExternalPending, onMoved: (message: string) => void): { title: string; body: ReactNode } {
    const { providerName: provider, email } = pending;
    const steps: Partial<Record<ExternalStep, () => { title: string; body: ReactNode }>> = {
        'choose-name': () => ({
            title: 'Choose your username',
            body: <ChooseName provider={provider} email={email} onMoved={onMoved} />,
        }),
        password: () => ({
            title: `Link ${provider} to your account`,
            body: <LinkWithPassword provider={provider} email={email} onMoved={onMoved} />,
        }),
        unconfirmed: () => ({
            title: 'That address is waiting to be confirmed',
            body: <Unconfirmed provider={provider} email={email} />,
        }),
        'other-method': () => ({
            title: 'You sign in another way',
            body: (
                <Leave>
                    The account using <strong className="text-fg">{email}</strong> signs in with{' '}
                    {pending.otherProviders.join(' or ')}. Sign in with that instead.
                </Leave>
            ),
        }),
        'linked-elsewhere': () => ({
            title: `Another ${provider} account is linked`,
            body: (
                <Leave>
                    The account using <strong className="text-fg">{email}</strong> is linked to a different{' '}
                    {provider} account. Sign in with that one, or another way you sign in to it.
                </Leave>
            ),
        }),
        'no-address': () => ({
            title: `${provider} did not give us an address`,
            body: (
                <Leave signUp>
                    {provider} did not tell us a verified email address for this account, so we cannot use it to sign
                    you in. Sign up with your email address instead.
                </Leave>
            ),
        }),
    };

    return steps[pending.step]?.() ?? {
        title: FAILURES.expired.title,
        body: <Ended text={FAILURES.expired.text} />,
    };
}

/** A step that ends here, with the way on: the sign-in dialog, or the sign-up one. */
function Leave({ children, signUp = false }: { children: ReactNode; signUp?: boolean }) {
    const authDialog = useAuthDialog();
    return (
        <div className="space-y-5">
            <p className="text-fg-soft leading-relaxed">{children}</p>
            <div className="flex flex-wrap gap-3">
                <button
                    type="button"
                    className="btn-primary px-5 py-2.5"
                    onClick={() => void forget().then(() => authDialog.open(signUp ? 'signup' : 'login'))}
                >
                    {signUp ? 'Sign up' : 'Sign in'}
                </button>
                <Cancel />
            </div>
        </div>
    );
}

/** Forgets the provider's answer this browser holds. Best effort: it lapses by itself within minutes. */
async function forget() {
    try {
        await apiFetch('/api/auth/external/pending', { method: 'DELETE' });
    } catch {
        // Unreachable: the answer expires on its own.
    }
}

function Cancel() {
    return (
        <button
            type="button"
            className="btn-outline px-5 py-2.5"
            onClick={() => void forget().then(() => loadPage('/'))}
        >
            Cancel
        </button>
    );
}

/**
 * What a step's write answered: the sign-in finished, and the browser goes where the reader set out from; the
 * answer leads somewhere else now; or a sentence for the form.
 */
async function finish(response: Response, onMoved: (message: string) => void): Promise<string | null> {
    const body = await bodyOf(response);
    if (response.ok) {
        // The API sends only a local path; loadPage checks it as well, since it decides where the page goes.
        loadPage((body as { returnUrl?: unknown }).returnUrl);
        return null;
    }

    if (response.status === 409) {
        onMoved(messageIn(body, 'Something changed while you were here.'));
        return null;
    }

    return everyMessageIn(body, 'That did not work. Please try again.');
}

const UNREACHABLE = 'We could not reach MyVideoGameList just now. Please try again.';

function ChooseName({ provider, email, onMoved }: { provider: string; email: string | null; onMoved: (message: string) => void }) {
    const [userName, setUserName] = useState('');
    const [error, setError] = useState<string | null>(null);
    const [saving, setSaving] = useState(false);

    const submit = async (event: React.FormEvent) => {
        event.preventDefault();
        setError(null);

        // Answered here so an obviously wrong name costs no round trip. The server applies the same rules,
        // a reserved list and availability, and its sentence replaces this one.
        const problem = userNameProblem(userName);
        if (problem !== null) {
            setError(problem);
            return;
        }

        setSaving(true);
        try {
            const response = await apiFetch('/api/auth/external/account', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ userName }),
            });
            const refusal = await finish(response, onMoved);
            if (refusal !== null || !response.ok) setSaving(false);
            setError(refusal);
        } catch {
            setError(UNREACHABLE);
            setSaving(false);
        }
    };

    return (
        <form onSubmit={submit} noValidate className="space-y-5">
            <p className="text-fg-soft leading-relaxed">
                {provider} says this is <strong className="text-fg">{email}</strong>, and nobody here uses it yet. Choose
                the name other people will know you by, and your account is ready.
            </p>
            <div className="dialog-field">
                <label className="dialog-label" htmlFor="continue-username">Username</label>
                <input
                    id="continue-username"
                    type="text"
                    className="dialog-input"
                    placeholder="letters, numbers and underscores"
                    value={userName}
                    onChange={event => setUserName(event.target.value)}
                    required
                    autoFocus
                    minLength={USERNAME_MIN_LENGTH}
                    maxLength={USERNAME_MAX_LENGTH}
                    autoComplete="username"
                    aria-describedby="continue-username-hint"
                />
                <p id="continue-username-hint" className="dialog-hint">
                    This is how you appear to other people. Your profile stays private until you choose to publish it.
                    We email this address only about your account, and only when you ask: a link to set a password.
                </p>
            </div>
            {error && <div className="dialog-error" role="alert">{error}</div>}
            <div className="flex flex-wrap gap-3">
                <button type="submit" className="btn-primary px-5 py-2.5" disabled={saving}>
                    {saving ? 'Creating account…' : 'Create account'}
                </button>
                <Cancel />
            </div>
        </form>
    );
}

function LinkWithPassword({ provider, email, onMoved }: { provider: string; email: string | null; onMoved: (message: string) => void }) {
    const authDialog = useAuthDialog();
    const [password, setPassword] = useState('');
    const [error, setError] = useState<string | null>(null);
    const [saving, setSaving] = useState(false);

    const submit = async (event: React.FormEvent) => {
        event.preventDefault();
        if (password.length === 0) {
            setError('Enter the password of your account here.');
            return;
        }

        setError(null);
        setSaving(true);
        try {
            const response = await apiFetch('/api/auth/external/link', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ password }),
            });
            const refusal = await finish(response, onMoved);
            if (refusal !== null || !response.ok) setSaving(false);
            setError(refusal);
        } catch {
            setError(UNREACHABLE);
            setSaving(false);
        }
    };

    return (
        <form onSubmit={submit} noValidate className="space-y-5">
            <p className="text-fg-soft leading-relaxed">
                An account here already uses <strong className="text-fg">{email}</strong>. Enter its password to link{' '}
                {provider} to it; after that, either way signs you in.
            </p>
            <div className="dialog-field">
                <label className="dialog-label" htmlFor="continue-password">Password</label>
                <input
                    id="continue-password"
                    type="password"
                    className="dialog-input"
                    value={password}
                    onChange={event => setPassword(event.target.value)}
                    required
                    autoFocus
                    autoComplete="current-password"
                />
                <button type="button" className="dialog-inline-link" onClick={() => authDialog.open('forgot-password')}>
                    Forgot password?
                </button>
            </div>
            {error && <div className="dialog-error" role="alert">{error}</div>}
            <div className="flex flex-wrap gap-3">
                <button type="submit" className="btn-primary px-5 py-2.5" disabled={saving}>
                    {saving ? 'Linking…' : `Link ${provider}`}
                </button>
                <Cancel />
            </div>
        </form>
    );
}

/**
 * An account at the address that never confirmed it. Nothing is linked to it: whoever chose its password never
 * proved the address. The reset link, sent to the address, sets a new password and confirms it, and is how its
 * owner claims it.
 */
function Unconfirmed({ provider, email }: { provider: string; email: string | null }) {
    const { requestPasswordReset } = useAuth();
    const [sent, setSent] = useState(false);
    const [sending, setSending] = useState(false);
    const [error, setError] = useState<string | null>(null);

    const send = async () => {
        if (email === null) return;
        setError(null);
        setSending(true);
        try {
            await requestPasswordReset(email);
            setSent(true);
        } catch (err) {
            setError(err instanceof Error ? err.message : UNREACHABLE);
        } finally {
            setSending(false);
        }
    };

    return (
        <div className="space-y-5">
            <p className="text-fg-soft leading-relaxed">
                An account here was started with <strong className="text-fg">{email}</strong>, but its address was never
                confirmed, so we cannot link {provider} to it. If it is yours, we can email you a link to set its
                password, which confirms the address too. Then continue with {provider} again.
            </p>
            {sent ? (
                <p className="text-fg-soft leading-relaxed" role="status">
                    The link is on its way to <strong className="text-fg">{email}</strong>.{' '}
                    <StillNothing />
                </p>
            ) : (
                <div className="flex flex-wrap gap-3">
                    <button type="button" className="btn-primary px-5 py-2.5" onClick={() => void send()} disabled={sending}>
                        {sending ? 'Sending…' : 'Email me the link'}
                    </button>
                    <Cancel />
                </div>
            )}
            {error && <div className="dialog-error" role="alert">{error}</div>}
        </div>
    );
}
