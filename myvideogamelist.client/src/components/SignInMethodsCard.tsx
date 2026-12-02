import { useEffect, useState } from 'react';
import { ErrorState } from '@/components/ErrorState';
import { useAuth } from '@/hooks/useAuth';
import { apiFetch, problemMessage } from '@/lib/api';
import type { SignInMethods, UserProfile } from '@/types/auth';
import { StillNothing } from './StillNothing';

type Load = { kind: 'loading' } | { kind: 'ready'; methods: SignInMethods } | { kind: 'failed'; retrying: boolean };

const FAILED: Load = { kind: 'failed', retrying: false };

/**
 * How this account signs in: whether it has a password, and the providers linked to it, with a way to set a
 * password where there is none and to take a provider off (ADR 0113 §5). Nothing at all where the account has
 * a password and the deployment offers no provider, which is every account until one is offered.
 *
 * A password is set through the reset link, never a form here: the link proves the inbox, and the session alone
 * must not be able to give an account the password that deleting it asks for.
 */
export function SignInMethodsCard({ user }: { user: UserProfile }) {
    const { requestPasswordReset } = useAuth();
    const [load, setLoad] = useState<Load>({ kind: 'loading' });
    const [error, setError] = useState<string | null>(null);
    const [busy, setBusy] = useState(false);
    const [linkSent, setLinkSent] = useState(false);
    // Each Try again reads once more; the failure stays drawn meanwhile, so its button keeps the focus.
    const [round, setRound] = useState(0);

    useEffect(() => {
        const controller = new AbortController();
        fetch('/api/user/sign-in', { signal: controller.signal })
            .then(async response => (response.ok ? { kind: 'ready', methods: await response.json() as SignInMethods } as const : FAILED))
            .then(next => {
                if (!controller.signal.aborted) setLoad(next);
            })
            .catch(() => {
                if (!controller.signal.aborted) setLoad(FAILED);
            });
        return () => controller.abort();
    }, [user.id, round]);

    if (load.kind === 'loading' || (load.kind === 'ready' && load.methods.hasPassword && load.methods.providers.length === 0)) {
        return null;
    }

    if (load.kind === 'failed') {
        return (
            <div className="user-card">
                <div className="user-card-label">Signing in</div>
                <ErrorState
                    title="We could not read how you sign in just now"
                    size="section"
                    retrying={load.retrying}
                    onRetry={() => {
                        setLoad({ kind: 'failed', retrying: true });
                        setRound(count => count + 1);
                    }}
                />
            </div>
        );
    }

    const { methods } = load;

    const sendLink = async () => {
        setError(null);
        setBusy(true);
        try {
            await requestPasswordReset(user.email);
            setLinkSent(true);
        } catch (err) {
            setError(err instanceof Error ? err.message : 'Could not send the link. Please try again.');
        } finally {
            setBusy(false);
        }
    };

    const unlink = async (id: string, name: string) => {
        setError(null);
        setBusy(true);
        try {
            const response = await apiFetch(`/api/user/sign-in/${encodeURIComponent(id)}`, { method: 'DELETE' });
            if (!response.ok) throw new Error(await problemMessage(response, `Could not take ${name} off. Please try again.`));
            setLoad({ kind: 'ready', methods: await response.json() as SignInMethods });
        } catch (err) {
            setError(err instanceof Error ? err.message : `Could not take ${name} off. Please try again.`);
        } finally {
            setBusy(false);
        }
    };

    const linkedCount = methods.providers.filter(provider => provider.linked).length;

    return (
        <div className="user-card">
            <div className="user-card-label">Signing in</div>
            <ul className="space-y-3 mt-2">
                <li>
                    <div className="user-card-value">Password</div>
                    {methods.hasPassword ? (
                        <p className="user-card-hint">Set. To change it, use Forgot password? when you sign in.</p>
                    ) : linkSent ? (
                        <p className="user-card-hint" role="status">
                            A link to set one is on its way to {user.email}. Setting it signs you out everywhere, and
                            takes off the services you sign in with until you next sign in with them. <StillNothing />
                        </p>
                    ) : (
                        <>
                            <p className="user-card-hint">
                                None yet. Deleting your account or starting over asks for one, so we can email you a
                                link to set it.
                            </p>
                            <button type="button" className="user-btn user-card-action" onClick={() => void sendLink()} disabled={busy}>
                                Email me a link
                            </button>
                        </>
                    )}
                </li>
                {methods.providers.map(provider => (
                    <li key={provider.id}>
                        <div className="user-card-value">{provider.name}</div>
                        {provider.linked ? (
                            <>
                                <p className="user-card-hint">Linked: it signs you in to this account.</p>
                                {(methods.hasPassword || linkedCount > 1) && (
                                    <button
                                        type="button"
                                        className="user-btn user-card-action"
                                        onClick={() => void unlink(provider.id, provider.name)}
                                        disabled={busy}
                                    >
                                        Take {provider.name} off
                                    </button>
                                )}
                            </>
                        ) : (
                            <p className="user-card-hint">
                                Not linked. Sign in with {provider.name} once, with this account&rsquo;s address, to link it.
                            </p>
                        )}
                    </li>
                ))}
            </ul>
            {error && <p className="mt-2 text-sm text-danger-300" role="alert">{error}</p>}
        </div>
    );
}
