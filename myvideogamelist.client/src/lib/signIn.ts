/**
 * Signing in with a provider, as the client addresses it (ADR 0113): where a sign-in begins, and the word a
 * failed one ends with after the `#` of `/continue-sign-in`.
 */

/** The pages a sign-in should not bring the reader back to: each is a link's own, and means nothing twice. */
const NOT_A_RETURN = new Set(['/confirm-email', '/reset-password', '/continue-sign-in']);

/**
 * The address that begins a sign-in with a provider: the API's, which sends the browser on to the provider,
 * with where to bring it back to. The API checks the return address itself (`LocalReturn`); this only keeps it
 * from naming a page that would be a dead end.
 */
export function providerStart(id: string, pathname: string, search: string, remember: boolean): string {
    const returnUrl = NOT_A_RETURN.has(pathname) ? '/' : pathname + search;
    const query = new URLSearchParams({ returnUrl, remember: String(remember) });
    return `/api/auth/external/${encodeURIComponent(id)}?${query}`;
}

/** Why a sign-in through a provider ended without one, as `ExternalSignInFailure` names it on the server. */
export type SignInFailure = 'cancelled' | 'unavailable' | 'failed' | 'expired' | 'not-offered';

const FAILURES: ReadonlySet<string> = new Set<SignInFailure>(['cancelled', 'unavailable', 'failed', 'expired', 'not-offered']);

/** The failure a fragment such as `#error=cancelled` names, or null for none it knows. */
export function failureIn(fragment: string): SignInFailure | null {
    const error = new URLSearchParams(fragment.startsWith('#') ? fragment.slice(1) : fragment).get('error');
    return error !== null && FAILURES.has(error) ? (error as SignInFailure) : null;
}

/**
 * Loads a page of this site afresh: where a sign-in finishes, so that everything signed in on the site starts
 * from the account it now has, rather than from the visitor the page was drawn for. Anything that is not a path
 * on this site is the home page.
 */
export function loadPage(path: unknown) {
    window.location.assign(isLocalPath(path) ? path : '/');
}

/** A path on this site: never another host, which `//` and a backslash both make of it in a browser. */
export function isLocalPath(path: unknown): path is string {
    return typeof path === 'string' && path.startsWith('/') && !path.startsWith('//') && !path.includes('\\');
}
