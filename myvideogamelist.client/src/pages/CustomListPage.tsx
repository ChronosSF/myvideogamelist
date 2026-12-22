import { useContext } from 'react';
import { Link, data, isRouteErrorResponse, useRevalidator } from 'react-router';
import { Avatar } from '@/components/Avatar';
import { CopyLinkButton } from '@/components/CopyLinkButton';
import { CoverImage } from '@/components/CoverImage';
import { EmptyState } from '@/components/EmptyState';
import { ErrorState } from '@/components/ErrorState';
import { GameCover } from '@/components/GameCover';
import { ReportButton } from '@/components/ReportButton';
import { AuthContext } from '@/contexts/AuthContext';
import { CustomListsContext } from '@/contexts/CustomListsContext';
import { RATE_LIMITED, isRateLimited } from '@/lib/api';
import { CACHE_NOT_FOUND, CACHE_PROFILE, PRIVATE_NO_STORE } from '@/lib/cache';
import { customListPath, listSlug, ownListPath } from '@/lib/customListPath';
import { formatCountOf } from '@/lib/format';
import { isPublicId, profilePath } from '@/lib/profilePath';
import { releaseYear } from '@/lib/releaseDate';
import { type SiteConfig, NOINDEX, pageMeta, redirectResponse, siteConfig } from '@/lib/seo';
import { formatDate } from '@/lib/stats';
import { isUpstreamFailure } from '@/lib/trace';
import { loaderFetch, upstreamFailure } from '@/lib/trace.server';
import { CURATED_BY, type PublicList } from '@/types/customList';
import type { Route } from './+types/CustomListPage';

/** A heroicon's path: a list of lines, for a list that is not there or has nothing on it. */
const LIST_ICON = 'M4 6h16M4 12h16M4 18h10';

/** How many covers load with the page: the first screen's, at a phone's width and a desktop's. */
const EAGER_COVERS = 4;

interface CustomListPageData {
    list: PublicList;
    /** For `meta`, which also runs in the browser and cannot read the environment there. */
    site: SiteConfig;
}

/**
 * Shared-cacheable as a profile is (`CACHE_PROFILE`), because it is identical for every reader: the API
 * behind it varies on nothing but the list's id, and the loader sends no cookie. Its owner sees exactly what a
 * stranger sees, and edits at `/lists/own/{listId}`. A withdrawal does not wait for the window: the list's own
 * events invalidate `/list/{listId}*`, and so does every event of its owner's that this page shows, the
 * handle and the picture beside it included (`specs/custom-lists.md` §11, ADR 0117). `/list/…` is not under
 * the edge's `/lists*` pattern, which is passed through uncached, so this page is kept like any other.
 *
 * The fallback fails closed, as the profile's does: this route is its own boundary, so these are the headers
 * its failures go out with.
 */
export function headers({ errorHeaders, loaderHeaders }: Route.HeadersArgs) {
    return {
        'Cache-Control': errorHeaders?.get('Cache-Control')
            ?? loaderHeaders.get('Cache-Control')
            ?? PRIVATE_NO_STORE,
    };
}

export function meta({ loaderData, error }: Route.MetaArgs) {
    if (!loaderData?.list) {
        const missing = isRouteErrorResponse(error) && error.status === 404;
        return [{ title: missing ? 'List not found - MyVideoGameList' : 'List unavailable - MyVideoGameList' }];
    }

    const { list, site } = loaderData;
    const { owner } = list;
    const title = owner === null
        ? `${list.name} - ${CURATED_BY}`
        : `${list.name}, a list by ${owner.userName} - MyVideoGameList`;
    // Cut by characters, as the address is, never through a letter outside the basic plane.
    const description = list.description !== null
        ? Array.from(list.description.replace(/\s+/g, ' ')).slice(0, 200).join('')
        : `${formatCountOf(list.total, 'game', 'games')} chosen by ${owner === null ? 'MyVideoGameList' : `${owner.userName} on MyVideoGameList`}.`;

    // A list with nothing on it is not worth a place in an index, and the sitemap leaves it out by the same
    // test, its total, so the two cannot disagree (ADR 0036 §4).
    if (list.total === 0) return [{ title }, { name: 'description', content: description }, NOINDEX];

    return pageMeta({
        site,
        title,
        description,
        // The id and name the API answered with, never the URL: the loader has already redirected any other
        // spelling here, so this is the address the page is rendered at.
        path: customListPath(list),
    });
}

/**
 * One request, the list with its owner and its games, read anonymously.
 *
 * **Only the list's id is looked up** (ADR 0096, 0117). The name after it is for people, so a page asked for
 * under any other spelling — an old name, other letter case, none — is a 301 to the address it has now, kept
 * by nobody, as the profile's is. A private list, a hidden one, one on a private profile, an id nobody holds
 * and one that cannot be an id are all one 404 (spec §6).
 */
export async function loader({ params, context }: Route.LoaderArgs) {
    const notFound = () => new Response('Not Found', {
        status: 404,
        statusText: 'Not Found',
        headers: { 'Cache-Control': CACHE_NOT_FOUND },
    });

    const { listId } = params;
    if (!isPublicId(listId)) throw notFound();

    let response: Response;
    try {
        response = await loaderFetch(context, `/api/published-lists/${listId}`);
    } catch {
        // The unreachable-API case, which `!response.ok` never reports.
        throw upstreamFailure(context, 'Failed to load this list.');
    }
    if (response.status === 404) throw notFound();
    if (!response.ok) throw upstreamFailure(context, 'Failed to load this list.');

    const list = (await response.json()) as PublicList;

    const slug = listSlug(list.name);
    if ((params.listName ?? '') !== slug) throw redirectResponse(customListPath(list), PRIVATE_NO_STORE);

    // A list whose games the game cache could not describe at all reads as empty, and is not kept at the edge
    // like that: caching a degraded render outlives what degraded it, as the profile's favourites are judged.
    const degraded = list.total > 0 && list.games.length === 0;

    return data<CustomListPageData>(
        { list, site: siteConfig() },
        { headers: { 'Cache-Control': degraded ? PRIVATE_NO_STORE : CACHE_PROFILE } },
    );
}

/**
 * A published list (`specs/custom-lists.md` §7): who made it, what it is, and its games in its owner's order,
 * numbered when it is ranked, each with what its owner said beside it. Everything here is the same for every
 * reader, so it can be kept at the edge; the owner's "Edit" link appears after hydration, once auth answers,
 * and only the owner sees it move. Every word is a text node, never markup.
 *
 * One of the site's own lists comes with no owner (spec §13): the page says the site curated it, links to no
 * profile and has no Report button, since the words are the site's.
 */
export function CustomListPage({ loaderData }: Route.ComponentProps) {
    const { list } = loaderData;
    const { owner } = list;
    // Read without the hook that insists on its provider, as the Report button reads it, so the page draws
    // anywhere a list can be drawn; a missing provider reads as nobody signed in.
    const user = useContext(AuthContext)?.user ?? null;
    const ownLists = useContext(CustomListsContext);
    // A curated list says nothing of whose account it is under, so the admin is known by holding it.
    const own = owner === null
        ? ownLists?.listFor(list.listId) !== undefined
        : user !== null && user.publicId === owner.publicId;
    const address = customListPath(list);

    return (
        <div className="max-w-4xl mx-auto px-4 sm:px-6 lg:px-8 pt-10 sm:pt-14 pb-16">
            {owner === null ? (
                <p className="type-kicker text-fg-faint">{CURATED_BY}</p>
            ) : (
                <>
                    <p className="type-kicker text-fg-faint">A list by</p>
                    <Link to={profilePath(owner)} className="mt-2 inline-flex items-center gap-2 text-fg-soft hover:underline-quiet">
                        <Avatar userName={owner.userName} avatarUrl={owner.avatarUrl} className="w-7 h-7 text-sm" />
                        {owner.displayName ? (
                            <span><bdi>{owner.displayName}</bdi> <span className="type-meta text-fg-faint">@{owner.userName}</span></span>
                        ) : <span>@{owner.userName}</span>}
                    </Link>
                </>
            )}

            <h1 className="mt-4 type-display text-4xl sm:text-5xl text-fg-strong text-balance" dir="auto">{list.name}</h1>
            {list.description !== null && (
                <p className="mt-4 max-w-2xl text-fg-soft whitespace-pre-line" dir="auto">{list.description}</p>
            )}
            <p className="mt-4 type-meta text-sm text-fg-faint">
                {formatCountOf(list.total, 'game', 'games')}
                {list.isRanked && ' · Ranked'}
                {` · Updated ${formatDate(list.updatedAt)}`}
            </p>

            <div className="mt-5 flex flex-wrap items-center gap-3">
                <CopyLinkButton path={address} label={`Copy the link to ${list.name}`} />
                {own && <Link to={ownListPath(list.listId)} className="btn-outline px-3 py-1.5 text-sm">Edit</Link>}
                {/* For the words its owner wrote on it: its name, its description and its notes (ADR 0076). */}
                {owner !== null && (
                    <ReportButton target={{ publicId: owner.publicId, listId: list.listId }} subject={`the list “${list.name}”`} label={`Report the list ${list.name}`} />
                )}
            </div>

            <section className="rule-heavy pt-2 mt-10">
                {list.games.length === 0 ? (
                    <EmptyState
                        icon={LIST_ICON}
                        size="section"
                        message="Nothing on this list yet."
                        detail={owner === null
                            ? 'Once we put games on it, they show here.'
                            : `Once ${owner.userName} puts games on it, they show here in the order they choose.`}
                    />
                ) : (
                    <ol className="divide-y divide-line">
                        {list.games.map((game, index) => {
                            const year = game.releaseDate === null ? null : releaseYear(game.releaseDate);
                            return (
                                <li key={game.id} className="flex items-start gap-4 py-4">
                                    {list.isRanked && (
                                        <span className="type-display text-2xl text-fg-faint w-10 shrink-0 text-right tabular-nums" aria-hidden="true">
                                            {index + 1}
                                        </span>
                                    )}
                                    <Link to={`/games/${game.id}`} className="shrink-0" tabIndex={-1} aria-hidden="true">
                                        {game.coverImageUrl !== null ? (
                                            <CoverImage
                                                url={game.coverImageUrl}
                                                alt=""
                                                sizes="4rem"
                                                eager={index < EAGER_COVERS}
                                                className="w-16 h-[5.333rem] rounded-sm object-cover"
                                            />
                                        ) : <GameCover url={null} className="w-16 h-[5.333rem]" sizes="4rem" />}
                                    </Link>
                                    <div className="min-w-0">
                                        <h2 className="type-title text-lg text-fg-strong">
                                            {list.isRanked && <><span className="sr-only">{`${index + 1}.`}</span>{' '}</>}
                                            <Link to={`/games/${game.id}`} className="hover:underline-quiet">{game.title}</Link>
                                            {year !== null && <>{' '}<span className="ml-1 type-meta text-sm text-fg-faint font-normal">{year}</span></>}
                                        </h2>
                                        {game.note !== null && <p className="mt-1 text-fg-soft" dir="auto">{game.note}</p>}
                                    </div>
                                </li>
                            );
                        })}
                    </ol>
                )}
                {list.games.length > 0 && list.games.length < list.total && (
                    <p className="mt-4 text-sm text-fg-muted">
                        {formatCountOf(list.total - list.games.length, 'game', 'games')} on this list cannot be shown just now.
                    </p>
                )}
            </section>
        </div>
    );
}

/**
 * What this page says when there is no list to show, inside the site's frame. A private list, a hidden one
 * and an id nobody holds are one 404 on purpose, so the words fit all of them and tell nobody which it was.
 */
export function ErrorBoundary({ error }: Route.ErrorBoundaryProps) {
    const revalidator = useRevalidator();
    const reference = isRouteErrorResponse(error) && isUpstreamFailure(error.data) ? error.data.traceId : null;
    const button = 'inline-flex items-center gap-1.5 px-4 py-2 btn-primary text-sm';

    return (
        <div className="max-w-4xl mx-auto px-4 sm:px-6 lg:px-8 py-16">
            {isRouteErrorResponse(error) && error.status === 404 ? (
                <EmptyState
                    icon={LIST_ICON}
                    message="There is no list to show here"
                    titleAs="h1"
                    detail="A list shows here once its owner publishes it, while their profile is public."
                >
                    <Link to="/games" className={button}>Browse games</Link>
                </EmptyState>
            ) : (
                <ErrorState
                    title="Failed to load this list"
                    titleAs="h1"
                    onRetry={isRateLimited(error) ? undefined : () => void revalidator.revalidate()}
                    retrying={revalidator.state === 'loading'}
                    reference={reference}
                >
                    {isRateLimited(error)
                        ? RATE_LIMITED
                        : 'Something went wrong on our side, so this list could not be loaded just now.'}
                </ErrorState>
            )}
        </div>
    );
}

export default CustomListPage;
