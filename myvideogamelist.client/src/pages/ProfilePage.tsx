import { Link, data, isRouteErrorResponse, useParams, useRevalidator } from 'react-router';
import { RATE_LIMITED, isRateLimited } from '@/lib/api';
import { CACHE_NOT_FOUND, CACHE_PROFILE, PRIVATE_NO_STORE } from '@/lib/cache';
import { lastPage, pageFrom } from '@/lib/paging';
import { isPublicId, profilePath } from '@/lib/profilePath';
import { type SiteConfig, NOINDEX, pageMeta, redirectResponse, siteConfig } from '@/lib/seo';
import { formatDate, formatHours, formatRate } from '@/lib/stats';
import { isUpstreamFailure } from '@/lib/trace';
import { loaderFetch, upstreamFailure } from '@/lib/trace.server';
import { MAX_SCORE } from '@/lib/score';
import type { PublicLists } from '@/types/customList';
import type { PublicFavourites, PublicProfile, PublicReviews } from '@/types/profile';
import { ActivityChart } from '@/components/ActivityChart';
import { Avatar } from '@/components/Avatar';
import { EmptyState } from '@/components/EmptyState';
import { ErrorState } from '@/components/ErrorState';
import { ProfileFavourites } from '@/components/ProfileFavourites';
import { ProfileLists } from '@/components/ProfileLists';
import { ScoreHistogram } from '@/components/ScoreHistogram';
import { StatTile } from '@/components/StatTile';
import { StatusBreakdown } from '@/components/StatusBreakdown';
import { PublicReviewList } from '@/components/PublicReviewList';
import { ReportButton } from '@/components/ReportButton';
import type { Route } from './+types/ProfilePage';
import '@/components/ProfileStats.css';
import './ProfilePage.css';

/** A heroicon's path: a bar chart, for a profile with nothing to count yet. */
const CHART_ICON = 'M9 19v-6a2 2 0 00-2-2H5a2 2 0 00-2 2v6a2 2 0 002 2h2a2 2 0 002-2zm0 0V9a2 2 0 012-2h2a2 2 0 012 2v10m-6 0a2 2 0 002 2h2a2 2 0 002-2m0 0V5a2 2 0 012-2h2a2 2 0 012 2v14a2 2 0 01-2 2h-2a2 2 0 01-2-2z';

/** A heroicon's path: a person's outline, for a profile that is not there to show. */
const USER_ICON = 'M16 7a4 4 0 11-8 0 4 4 0 018 0zM12 14a7 7 0 00-7 7h14a7 7 0 00-7-7z';

/**
 * The body of the 404 for a `?page=` that names no page of reviews, which the boundary words apart from
 * the profile's own 404. It is still the same 404 that ADR 0027 §9 makes it, in status and in caching;
 * only the words differ. Telling the two apart gives nothing away (§7): a malformed page is refused
 * before the profile is asked for, whoever the name belongs to, and a page past the last only once the
 * profile has answered, so its owner has already made it public.
 */
const NO_SUCH_PAGE = 'No such page of reviews.';

interface ProfilePageData {
    profile: PublicProfile;
    /** Null when the reviews request failed. Not the same as having written none. */
    reviews: PublicReviews | null;
    /** Null when the favourites request failed. Not the same as having none. */
    favourites: PublicFavourites | null;
    /** Null when the published lists' request failed. Not the same as having none (ADR 0117). */
    lists: PublicLists | null;
    /** Which page of reviews this is. Everything above the reviews is the same on every one. */
    page: number;
    /** For `meta`, which also runs in the browser and cannot read the environment there. */
    site: SiteConfig;
}

/**
 * Shared-cacheable, because this page is identical for every reader.
 *
 * That is a property of the endpoints behind it rather than a hope: `/api/users/{publicId}` is
 * anonymous and varies on nothing but the id, and the loader below sends no credentials — the
 * profile's own owner sees exactly what a stranger sees, and their private figures live on
 * `/user`. If this page ever grows a per-viewer state such as "you follow this person", that stops
 * being true and this policy has to change with it.
 *
 * It does vary on `?page=`, which pages the reviews. **The CloudFront cache key for this route must
 * include `page`**, the same rule `/games` has for `search`, or every visitor is served whichever
 * page populated the edge first.
 *
 * The loader overrides it when the reviews or the favourites failed, for the reason the home page
 * does: caching a degraded render pins the failure at the edge long after the failure is over.
 *
 * The loader states a policy on every answer, and a thrown 404 or 502 carries its own, so the
 * fallback is reached only by a loader that threw something else. It fails closed, as the root does:
 * this route has its own ErrorBoundary, so these are the headers its failures go out with, and
 * `CACHE_PROFILE` there would keep a broken page at the edge for an hour.
 */
export function headers({ errorHeaders, loaderHeaders }: Route.HeadersArgs) {
    return {
        'Cache-Control': errorHeaders?.get('Cache-Control')
            ?? loaderHeaders.get('Cache-Control')
            ?? PRIVATE_NO_STORE,
    };
}

export function meta({ loaderData, error }: Route.MetaArgs) {
    // Undefined when the loader threw, in which case the error boundary supplies the page.
    if (!loaderData?.profile) {
        const missing = isRouteErrorResponse(error) && error.status === 404;
        return [{ title: missing ? 'Profile not found - MyVideoGameList' : 'Profile unavailable - MyVideoGameList' }];
    }

    const { profile, page, site } = loaderData;
    // The handle leads the title and the display name follows it: a search result or a tab is
    // somewhere the handle identifies the account, and a title cut short must not cut the handle off
    // in favour of a name anybody may choose. Tested for presence rather than against null, as below,
    // so an API a release behind during a rolling deploy — no field at all — renders the page as it
    // was rather than "undefined" into a page the edge then keeps for an hour.
    const name = profile.displayName
        ? `${profile.userName} (${profile.displayName})`
        : profile.userName;
    // Each page of reviews is its own URL, so each gets its own title: two pages indexed under one
    // title read as duplicates of each other.
    const title = page > 1
        ? `${name}, reviews page ${page} - MyVideoGameList`
        : `${name} - MyVideoGameList`;
    const finished = profile.library.byStatus.finished;
    const description = `${profile.userName} has finished ${finished} `
        + `${finished === 1 ? 'game' : 'games'} and is tracking ${profile.library.tracked} `
        + 'on MyVideoGameList.';

    // Published, with nothing on it yet. A page of zeroes is not worth a place in an index, and it
    // leaves by itself the moment its owner records anything public. **The API decides, not this
    // page**: `listed` is the answer of the query the sitemap runs, so the two cannot disagree, and a
    // sitemap that lists a page marked `noindex` is reported as an error for every such page. Nothing
    // here restates the test over the figures (issue 346). Only an explicit `false` marks the page,
    // because an API a release behind sends no `listed`, and a page the edge keeps for an hour must
    // not be marked `noindex` while that release's sitemap may still list it.
    if (profile.listed === false) {
        return [{ title }, { name: 'description', content: description }, NOINDEX];
    }

    return [
        ...pageMeta({
            site,
            title,
            description,
            // The id and the name the API answered with, never the URL (ADR 0036 §6): the loader has
            // already redirected any other name here, so this is the address the page is rendered at.
            // Each page of reviews is a document of its own and says so. The handle, never the
            // display name, which is in no URL and belongs to nobody exclusively.
            path: profilePath(profile, page),
            type: 'profile',
        }),
        { property: 'profile:username', content: profile.userName },
    ];
}

/**
 * Four requests, and only one of them may fail the page.
 *
 * The profile itself touches no third party, so it either answers or the profile is not there. The
 * reviews, the favourites and the published lists (ADR 0117) need game titles and covers, so they can fail
 * while everything else is fine — and they are still fetched here rather than after hydration, because the
 * reviews are the text a crawler came for (ROADMAP D8/D9), and text loaded by an effect is text that
 * was not indexed. The same reasoning is why the pages of them are URLs rather than a "load more"
 * button. The favourites ride along for the same reason and because a row of covers arriving after
 * the page would push the whole profile down under the reader.
 *
 * **Only the id is looked up** (ADR 0096). The name after it is the owner's to change, so a page asked
 * for under any other name — an old one, a wrong one, the right one in other letter case, or none — is
 * a 301 to the address it has now, its page of reviews kept. A private profile, an id nobody holds and
 * a segment that cannot be an id are all one 404, deliberately, and become the same page here.
 */
export async function loader({ params, request, context }: Route.LoaderArgs) {
    // A thrown Response carries its own headers, and `headers` above hands them on. A 404 gets a
    // short shared TTL; a 502 gets none, because caching an upstream failure outlives the failure.
    const notFound = (body = 'Not Found') => new Response(body, {
        status: 404,
        statusText: 'Not Found',
        headers: { 'Cache-Control': CACHE_NOT_FOUND },
    });

    const badGateway = () => upstreamFailure(context, 'Failed to load profile.');

    // One that cannot be an id is the API's 404 for an id nobody holds, answered without asking it.
    const { publicId } = params;
    if (!isPublicId(publicId)) throw notFound();

    // `?page=` names a page of reviews or it names nothing, and nothing is a 404 like any other
    // URL that resolves to no resource. There are unboundedly many malformed and out-of-range
    // values, and a crawler must not be handed a 200 for each of them.
    const page = pageFrom(new URL(request.url).searchParams.get('page'));
    if (page === null) throw notFound(NO_SUCH_PAGE);

    // The three that need IGDB are asked beside the profile rather than after it, so a page waits for the
    // slowest of four rather than for two in a row, and are called off when the page turns out to be a
    // 404, a failure or a redirect, so that neither keeps the API working for nobody. `allSettled` rather
    // than `all`: a rejection from either must not take the profile down with it, and the rejections an
    // abort causes land there too rather than unhandled. `loaderFetch` logs none of those.
    const unneeded = new AbortController();
    const extras = Promise.allSettled([
        loaderFetch(context, `/api/users/${publicId}/reviews?page=${page}`, { signal: unneeded.signal }),
        loaderFetch(context, `/api/users/${publicId}/favourites`, { signal: unneeded.signal }),
        loaderFetch(context, `/api/users/${publicId}/lists`, { signal: unneeded.signal }),
    ]);
    const [profileResult] = await Promise.allSettled([loaderFetch(context, `/api/users/${publicId}`)]);
    const callOff = (answer: Response) => {
        unneeded.abort();
        return answer;
    };

    // A rejection is the unreachable-API case, which `!response.ok` never reports.
    if (profileResult.status === 'rejected') throw callOff(badGateway());
    if (profileResult.value.status === 404) throw callOff(notFound());
    if (!profileResult.value.ok) throw callOff(badGateway());

    const profile = await (profileResult.value.json() as Promise<PublicProfile>).catch((error: unknown) => {
        unneeded.abort();
        throw error;
    });

    // The name the profile has now, spelt as its owner spelt it, is the page's one address. Anything
    // else is sent there for good: a link from before a rename, a name typed in capitals, the bare id.
    // **Kept by nobody** (ADR 0096 §4). A permanent redirect with no policy is one a browser may keep for
    // good, and a redirect the edge kept could meet a page the edge rendered after a rename and before
    // its invalidation landed, under the other name: either way two names would send a reader round in a
    // loop. It costs a request to the origin for each old link followed, and it names the profile, so
    // nothing has to take it back from anywhere.
    if (params.userName !== profile.userName) throw callOff(redirectResponse(profilePath(profile, page), PRIVATE_NO_STORE));

    const [reviewsResult, favouritesResult, listsResult] = await extras;

    // Anything short of a 200 here costs the review list and nothing else.
    const reviews = reviewsResult.status === 'fulfilled' && reviewsResult.value.ok
        ? await reviewsResult.value.json() as PublicReviews
        : null;

    // Past the last page is the same 404, judged from the response rather than from a page-size
    // constant this file would otherwise have to keep in step with the server. When the reviews
    // request failed there is nothing to judge by, and the degraded page renders as it would for
    // page one — uncached, so the failure is not pinned at the edge under this URL either.
    if (reviews !== null && page > lastPage(reviews.total, reviews.pageSize)) throw notFound(NO_SUCH_PAGE);

    const favourites = favouritesResult.status === 'fulfilled' && favouritesResult.value.ok
        ? await favouritesResult.value.json() as PublicFavourites
        : null;

    // A failed favourites request degrades the render only for somebody who has favourites; for
    // anybody else the page is the same either way, and there is no failure in it to pin. An answer
    // that resolved none of them reads the same on the page and counts the same here: the service
    // leaves out a row IGDB cannot resolve, and such gaps have been transient before.
    const noFavouritesResolved = profile.favourites > 0 && (favourites?.games.length ?? 0) === 0;

    // The published lists, as the favourites: a failure degrades the render only for somebody who has some.
    const lists = listsResult.status === 'fulfilled' && listsResult.value.ok
        ? await listsResult.value.json() as PublicLists
        : null;
    const listsFailed = (profile.lists ?? 0) > 0 && lists === null;

    const degraded = reviews === null || noFavouritesResolved || listsFailed;

    return data<ProfilePageData>(
        { profile, reviews, favourites, lists, page, site: siteConfig() },
        { headers: { 'Cache-Control': degraded ? PRIVATE_NO_STORE : CACHE_PROFILE } },
    );
}

export function ProfilePage({ loaderData }: Route.ComponentProps) {
    const { profile, reviews, favourites, lists } = loaderData;
    const { activity, library, scores, playtime } = profile;

    // Published, with nothing on it at all: nothing recorded, wished for or chosen as a favourite, and
    // no month with anything in it. A page of dashes and empty bars would be noise where one sentence
    // is the whole answer, as the owner's own profile judges the same case. Narrower than `listed`,
    // which is about a search index: a wishlist alone is not worth indexing, but it is something to
    // show — its size, under the bars — so a profile with one keeps its sections. `recorded` here is
    // the public count, which leaves out a game holding only something private (issue 346).
    const nothingAtAll = library.recorded === 0
        && library.wishlisted === 0
        && profile.favourites === 0
        && (profile.lists ?? 0) === 0
        && activity.trackingSince === null
        && activity.months.length === 0;

    return (
        <div className="public-profile">
            <div className="public-profile-inner">
                <header className="public-profile-header">
                    <div className="public-profile-heading">
                        <Avatar
                            userName={profile.userName}
                            avatarUrl={profile.avatarUrl}
                            className="public-profile-avatar"
                        />
                        <div className="public-profile-identity">
                            {/* The handle stays in the heading when there is a display name: it is
                                what says whose page this is, and the display name is anybody's to
                                choose (ADR 0027). `bdi`, so a name written right to left cannot
                                reorder the handle beside it. */}
                            <h1 className="public-profile-name">
                                {profile.displayName ? (
                                    <>
                                        <bdi>{profile.displayName}</bdi>{' '}
                                        <span className="public-profile-handle">@{profile.userName}</span>
                                    </>
                                ) : profile.userName}
                            </h1>
                            {/* Not a join date — there is no such column, and inventing one for
                                accounts that predate it would be inventing a fact. It is the first
                                status change, never an imported date (ADR 0047), so a library that
                                was imported and never moved has none — and is not "nothing tracked"
                                either, with its games on the page below. That case says nothing
                                rather than something untrue. A profile with nothing at all says
                                so once, below. */}
                            {activity.trackingSince !== null ? (
                                <p className="public-profile-since">
                                    {`Tracking games here since ${formatDate(activity.trackingSince)}.`}
                                </p>
                            ) : library.recorded === 0 && !nothingAtAll ? (
                                <p className="public-profile-since">Has not tracked anything here yet.</p>
                            ) : null}
                        </div>
                    </div>

                    {/* A text node, so it is plain text whatever it contains: nothing in it is
                        markup, a link or a format. Its line breaks are its owner's, and `dir="auto"`
                        sets it right to left when that is how it was written. */}
                    {profile.bio ? (
                        <p className="public-profile-bio" dir="auto">{profile.bio}</p>
                    ) : null}

                    {/* For the three things above that the owner wrote about themselves: the name, the
                        picture and the bio (ADR 0076). The same for every reader, so the page stays one
                        document at the edge; taken off the owner's own page after hydration. */}
                    <div className="public-profile-report">
                        <ReportButton
                            target={{ publicId: profile.publicId }}
                            subject={`@${profile.userName}'s profile`}
                            label={`Report @${profile.userName}'s profile`}
                        />
                    </div>
                </header>

                {/* In the lists page's voice: what is not here, and what would put something here.
                    Said to whoever is reading, who is usually not its owner, so it tells them what the
                    page will show and never asks them to do anything. */}
                {nothingAtAll ? (
                    <EmptyState
                        icon={CHART_ICON}
                        message={`${profile.userName} has not tracked anything here yet.`}
                        detail="Once they add games to their lists, this page will show what they play and finish, how they score games, and the reviews they publish."
                    />
                ) : (
                    // Under the heavy rule a section opens with, below who it is.
                    <section className="profile-stats rule-heavy pt-6">
                        {/* First, before any figure: the favourites are the one part of a profile its
                            owner chose in order to be looked at. */}
                        <ProfileFavourites
                            userName={profile.userName}
                            count={profile.favourites}
                            favourites={favourites}
                        />

                        {/* What they made to be read, beside what they chose to be looked at (ADR 0117). */}
                        <ProfileLists owner={profile} count={profile.lists ?? 0} lists={lists} />

                        <div className="profile-tiles">
                            <StatTile
                                label="games tracked"
                                value={String(library.tracked)}
                                hint={library.recorded === library.tracked
                                    ? 'across the five lists'
                                    : `across the five lists, ${library.recorded} recorded in all`}
                            />
                            <StatTile
                                label="completion rate"
                                value={library.completionRate === null
                                    ? null
                                    : formatRate(library.completionRate)}
                                hint={library.completionRate === null
                                    ? 'nothing finished or dropped yet'
                                    : 'of the games they have finished or dropped'}
                            />
                            <StatTile
                                label="mean score"
                                value={scores.mean === null ? null : scores.mean.toFixed(1)}
                                hint={scores.mean === null
                                    ? 'no scores yet'
                                    : `out of ${MAX_SCORE}, over ${scores.scored} `
                                        + `${scores.scored === 1 ? 'game' : 'games'}`}
                            />
                            <StatTile
                                label="hours logged"
                                value={playtime.withHours === 0
                                    ? null
                                    : formatHours(playtime.totalMinutes / 60)}
                                hint={playtime.withHours === 0
                                    ? 'no playthroughs with hours on them'
                                    : `over ${playtime.withHours} of ${playtime.playthroughs} `
                                        + `${playtime.playthroughs === 1 ? 'playthrough' : 'playthroughs'}`}
                            />
                        </div>

                        {/* Paired as they are on the owner's own profile, so the two stay one layout. */}
                        <div className="profile-columns">
                            <StatusBreakdown
                                title="Where their games sit"
                                byStatus={library.byStatus}
                                caption={library.wishlisted === 0
                                    ? 'Nothing on their wishlist. It is a separate axis, so a wishlisted game can also sit in one of these.'
                                    : `Plus ${library.wishlisted} on their wishlist, which is a separate axis — a game can be on it and in a list at once.`}
                            />

                            <section className="profile-section">
                                <h3 className="profile-section-title">How they score</h3>
                                <ScoreHistogram scores={scores} owner={profile.userName} />
                            </section>
                        </div>

                        <section className="profile-section">
                            <h3 className="profile-section-title">What they start and finish</h3>
                            {activity.months.length === 0 ? (
                                <p className="profile-empty">
                                    No status changes or playthrough dates recorded yet. The games they
                                    start, finish and drop will show here, month by month.
                                </p>
                            ) : <ActivityChart months={activity.months} />}
                            {activity.longestStreakMonths > 0 && (
                                <p className="profile-caption">
                                    {activity.currentStreakMonths > 0
                                        ? `On a ${activity.currentStreakMonths}-month finishing streak. `
                                        : 'Not on a finishing streak right now. '}
                                    {`Their longest is ${activity.longestStreakMonths} months.`}
                                </p>
                            )}
                        </section>

                        <PublicReviewList
                            publicId={profile.publicId}
                            userName={profile.userName}
                            reviews={reviews}
                            total={profile.reviews}
                        />
                    </section>
                )}

                <p className="public-profile-footer">
                    <Link to="/games">Browse games on MyVideoGameList</Link>
                </p>
            </div>
        </div>
    );
}

/**
 * What this page says when there is no profile to show, inside the site's frame rather than in place
 * of it.
 *
 * A private profile and an id nobody holds are one 404 on purpose (ADR 0027 §7), so the words fit both
 * and tell nobody which it was: what would put a profile here is its owner making it public, and that
 * is what is said. A page of reviews that is not there is the same 404 with
 * words of its own, which give nothing away — see `NO_SUCH_PAGE`. A failure is said as the lists page
 * says one, with its retry. The profile needs nothing from IGDB, so a failure here is ours.
 */
export function ErrorBoundary({ error }: Route.ErrorBoundaryProps) {
    const revalidator = useRevalidator();
    const { publicId = '', userName } = useParams();
    const button = 'inline-flex items-center gap-1.5 px-4 py-2 btn-primary text-sm';
    // The id of the request that failed, when the failure says, as the root's boundary shows it: this
    // one takes the root's place for this page's failures, and the id is what a report can quote.
    const reference = isRouteErrorResponse(error) && isUpstreamFailure(error.data) ? error.data.traceId : null;

    return (
        <div className="public-profile">
            <div className="public-profile-inner">
                {isRouteErrorResponse(error) && error.status === 404 && error.data === NO_SUCH_PAGE ? (
                    <EmptyState
                        icon={USER_ICON}
                        message="There is no such page of reviews"
                        titleAs="h1"
                        detail="This address asks for a page of reviews that is not there: past the last one, or not a page number at all."
                    >
                        {/* The id is well formed by now, since a malformed one is refused first; the name, if
                            there was one, is redirected by the first page if it is not the profile's. */}
                        <Link to={userName ? profilePath({ publicId, userName }) : `/u/${publicId}`} className={button}>
                            Go to the first page
                        </Link>
                    </EmptyState>
                ) : isRouteErrorResponse(error) && error.status === 404 ? (
                    <EmptyState
                        icon={USER_ICON}
                        message="There is no profile to show here"
                        titleAs="h1"
                        detail="A profile shows here once its owner makes it public."
                    >
                        <Link to="/games" className={button}>Browse games</Link>
                    </EmptyState>
                ) : (
                    <ErrorState
                        title="Failed to load this profile"
                        titleAs="h1"
                        // Not for the edge's 429, which asking again at once only prolongs (ADR 0098).
                        onRetry={isRateLimited(error) ? undefined : () => void revalidator.revalidate()}
                        retrying={revalidator.state === 'loading'}
                        reference={reference}
                    >
                        {isRateLimited(error)
                            // The edge's, for this reader's address alone (ADR 0098).
                            ? RATE_LIMITED
                            : 'Something went wrong on our side, so this profile could not be loaded just now.'}
                    </ErrorState>
                )}
            </div>
        </div>
    );
}

export default ProfilePage;
