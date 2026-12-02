import { useEffect, useState } from 'react';
import type { SignInProvider } from '@/types/auth';

/**
 * The providers this deployment offers sign-in with, asked of the API when a dialog opens (ADR 0113), as the
 * sign-up form asks for Turnstile's site key (ADR 0092 §4): one build serves every environment, and each
 * environment's keys are its own.
 *
 * Empty until the API answers, and empty for good when it does not: a provider's button is an extra way in,
 * and the form beside it works without it. Sent with the browser's default credentials, never `omit`, which
 * would withhold a basic-auth door's credential from a path it does not let through.
 */
export function useSignInProviders(): SignInProvider[] {
    const [providers, setProviders] = useState<SignInProvider[]>([]);

    useEffect(() => {
        const controller = new AbortController();

        fetch('/api/auth/providers', { signal: controller.signal })
            .then(response => (response.ok ? response.json() : []))
            .then((answer: unknown) => {
                if (!controller.signal.aborted) setProviders(Array.isArray(answer) ? answer.filter(isProvider) : []);
            })
            .catch(() => {
                // Unreachable, or aborted: no buttons, which is what a deployment with no keys shows too.
            });

        return () => controller.abort();
    }, []);

    return providers;
}

function isProvider(value: unknown): value is SignInProvider {
    return typeof value === 'object' && value !== null
        && typeof (value as SignInProvider).id === 'string'
        && typeof (value as SignInProvider).name === 'string';
}
