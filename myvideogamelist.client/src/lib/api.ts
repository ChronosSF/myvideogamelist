import { isRouteErrorResponse } from 'react-router';

/**
 * Resolves an API path for whichever side of the render it is called from.
 *
 * In the browser a relative "/api/..." resolves against the current origin and the
 * dev server proxies it to ASP.NET. On the server there is no origin to resolve
 * against, so loaders need the backend's absolute URL.
 *
 * The default targets the backend's plain-HTTP endpoint deliberately: the HTTPS one
 * uses the ASP.NET dev certificate, which Node's fetch rejects.
 */
export function apiUrl(path: string): string {
    if (typeof document !== 'undefined') return path;

    const base = process.env.API_BASE_URL ?? 'http://localhost:5039';
    return new URL(path, base).toString();
}

/**
 * The header the API requires on every write.
 *
 * Its value is never read. What it proves is that the request was made by script this site
 * served: a form on another site can POST anywhere but cannot add a header, and script on another
 * site can add one only if this API answers a CORS preflight, which it does not. See
 * `MyVideoGameList.Server/Security/CsrfHeaderMiddleware.cs`.
 */
export const REQUEST_HEADER = 'X-MVGL-Request';

/**
 * A request to this API, carrying the two things a call to it needs: the session cookie, and — for
 * anything that changes state — the header the server requires.
 *
 * **Every write goes through this.** One sent with bare `fetch` is refused with a 403, in local
 * development as well as deployed, which is the intended way to find that out. Reads may use
 * either, and several deliberately send no credentials at all.
 */
export function apiFetch(path: string, init: RequestInit = {}): Promise<Response> {
    const method = (init.method ?? 'GET').toUpperCase();
    const safe = method === 'GET' || method === 'HEAD' || method === 'OPTIONS';

    const headers = new Headers(init.headers);
    if (!safe) headers.set(REQUEST_HEADER, '1');

    return fetch(apiUrl(path), { credentials: 'include', ...init, headers });
}

/**
 * What the site says when the edge has refused this address for sending too much: the rate rule in
 * front of the distribution answers 429 with a page of its own, which no reader here parses
 * (`infra/src/Infra/WafStack.cs`, ADR 0098). Never a sentence that says something failed on our side,
 * because nothing did, and the reader is the one who can make it stop.
 */
export const RATE_LIMITED =
    'Too many requests have come from your network address in the last few minutes. Wait a few minutes, then try again.';

/**
 * Whether a route failed because the edge refused its `.data` request for the rate: React Router throws
 * any 4xx that did not come from its own server as a route error with that status, and the body as
 * text. No loader answers 429 itself, since nothing a loader calls is rate limited (ADR 0033 §2), so a
 * page's 429 is always the edge's.
 */
export function isRateLimited(error: unknown): boolean {
    return isRouteErrorResponse(error) && error.status === 429;
}

/**
 * The sentence for a write that shows a fixed one rather than reading the body - the lists', the
 * wishlist's, the favourites' and the hand orders' - given the response it got, or null for a request
 * that never arrived: the edge's `RATE_LIMITED` for a 429, the write's own `fallback` for anything
 * else, so that one refusal reads the same whichever control was pressed.
 */
export function refusedWith(response: Response | null, fallback: string): string {
    return response?.status === 429 ? RATE_LIMITED : fallback;
}

/**
 * A failed response's body, or null when it is not JSON at all — a proxy error page, or an empty
 * 500. Read once, because a body can only be read once.
 *
 * A 429 that is not JSON is the edge's rate rule, never the API, whose own 429s are `ProblemDetails`
 * with a sentence of their own; it reads as a `ProblemDetails` carrying `RATE_LIMITED`, so that every
 * write's message says what happened rather than its generic fallback.
 */
export async function bodyOf(response: Response): Promise<unknown> {
    try {
        return await response.json();
    } catch {
        return response.status === 429 ? { title: 'Too many requests', detail: RATE_LIMITED } : null;
    }
}

/**
 * The message a failed write should show the user, from the body it answered with.
 *
 * ASP.NET returns two shapes and they are not interchangeable. `ValidationProblemDetails` puts
 * the useful sentence inside `errors`, keyed by field — that is what the username endpoint returns
 * for "taken", "reserved" and "too soon", and reading only `message` would show a generic failure
 * in place of the one thing the user needs to know. `detail` or `title` alone is a plain
 * `ProblemDetails` — a rate-limited login, or anything the framework answers before a controller
 * runs. Beside them, `{ message }` is what this API's own sign-in failures carry.
 */
export function messageIn(body: unknown, fallback: string): string {
    if (typeof body !== 'object' || body === null) return fallback;

    const { errors, message, detail, title } = body as {
        errors?: unknown;
        message?: unknown;
        detail?: unknown;
        title?: unknown;
    };

    const first = sentencesIn(errors)[0];
    if (first) return first;

    // `message` is what this API's own auth failures carry. `detail` and `title` are
    // ProblemDetails, which is what the framework produces - a rate-limited login being the
    // one where the fallback ("Login failed") would be actively misleading.
    for (const candidate of [message, detail, title]) {
        if (typeof candidate === 'string' && candidate.length > 0) return candidate;
    }

    return fallback;
}

/**
 * Every sentence a refusal gives, where `messageIn` takes the first: for the two forms Identity judges, a
 * sign-up and a new password. It can refuse a password on several counts at once — too short, and no
 * digit — and somebody shown only the first would fix it and be refused again for the second. The
 * sentences of every field, in the order the API gave them; anything else is read as `messageIn` reads it.
 */
export function everyMessageIn(body: unknown, fallback: string): string {
    const errors = typeof body === 'object' && body !== null ? (body as { errors?: unknown }).errors : undefined;
    return sentencesIn(errors).join(' ') || messageIn(body, fallback);
}

/** The sentences of a `ValidationProblemDetails`' `errors`, every field's in turn, or none. */
export function sentencesIn(errors: unknown): string[] {
    if (typeof errors !== 'object' || errors === null || Array.isArray(errors)) return [];

    return Object.values(errors as Record<string, unknown>)
        .flatMap(value => (Array.isArray(value) ? (value as unknown[]) : []))
        .filter((text): text is string => typeof text === 'string' && text.length > 0);
}

/**
 * The sentence a failed request should show the user: its body read as `messageIn` reads it, or
 * `fallback`. Every write that reports the server's refusal goes through this, so a sentence the API
 * gives is never replaced by a generic one.
 */
export async function problemMessage(response: Response, fallback: string): Promise<string> {
    return messageIn(await bodyOf(response), fallback);
}
