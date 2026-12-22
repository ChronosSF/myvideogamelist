import { useAuth } from '@/hooks/useAuth';
import { useAdminStats } from '@/hooks/useAdminStats';
import { useCalendarAdmin } from '@/hooks/useCalendarAdmin';
import { useCuratedListsAdmin } from '@/hooks/useCuratedListsAdmin';
import { useModerationAdmin } from '@/hooks/useModerationAdmin';
import { AdminStatsCard } from '@/components/AdminStatsCard';
import { ComingSoonPicksCard } from '@/components/ComingSoonPicksCard';
import { CuratedListCard } from '@/components/CuratedListCard';
import { CuratedEventsCard } from '@/components/CuratedEventsCard';
import { LoadingState } from '@/components/LoadingState';
import { ModerationCard } from '@/components/ModerationCard';
import { PageHeader } from '@/components/PageHeader';
import { ShowcaseNamesCard } from '@/components/ShowcaseNamesCard';
import { Skeleton } from '@/components/Skeleton';
import { PRIVATE_NO_STORE } from '@/lib/cache';
import { NOINDEX } from '@/lib/seo';
import './AdminPage.css';

/** One person's working page: never stored anywhere between the server and them (spec §7, A4). */
export function headers() {
    return { 'Cache-Control': PRIVATE_NO_STORE };
}

export function meta() {
    return [
        { title: 'Admin - MyVideoGameList' },
        // A crawler is served the signed-out shell, which is a page about nothing.
        NOINDEX,
    ];
}

function Notice({ children }: { children: React.ReactNode }) {
    return (
        <div className="flex flex-col items-center gap-4 py-24 text-center" role="status">
            <p className="text-fg-muted text-sm">{children}</p>
        </div>
    );
}

/** One of the page's cards before its data: the card's own frame and height, its title and its hint. */
function CardSkeleton({ height }: { height: string }) {
    return (
        <div className={`admin-card skeleton-sheen ${height}`}>
            <Skeleton className="block h-6 w-48 rounded" />
            <Skeleton className="block h-4 w-full max-w-lg mt-2 rounded-sm" />
            <Skeleton className="block h-10 w-full max-w-md mt-5 rounded-lg" />
        </div>
    );
}

/**
 * The two cards before the calendar's data arrives, in the cards' own frames and at the heights they
 * came to at a desktop's width with the calendar's data in them (543 and 249 pixels), so the cards land
 * on them. A narrower screen stacks the forms' fields, and the cards grow past these. Before the account
 * is known it stands for the whole page, short by the statistics card, which opens above it once the
 * page is an admin's and draws its own "Counting…" in its own frame (ADR 0051).
 */
function AdminSkeleton({ label }: { label: string }) {
    return (
        <LoadingState label={label}>
            <CardSkeleton height="min-h-[543px]" />
            <CardSkeleton height="min-h-[249px]" />
        </LoadingState>
    );
}

/**
 * The admin page. It shows what members do, counted (ADR 0051), and edits the release calendar's
 * curated events and showcase names (spec §7) and the home page's Coming soon picks (ADR 0071), and it makes
 * the site's own lists from a pasted block and hides or shows them (ADR 0118). The one
 * part that touches a member's own words is the reports: on a reader's report it hides a review or clears a
 * name, picture or bio, and nothing else of a member's (ADR 0076).
 *
 * The page is the same for everybody who reaches it, and the navbar links to it only for an admin;
 * neither is the guard. Every request it makes is refused by the server's policy unless the account
 * is named in configuration, so somebody who types the address in gets a sentence, not the data.
 * The parts load apart, so a count that fails leaves the reports and the calendar usable; a refusal from
 * any is the whole page's answer, said once.
 */
export function AdminPage() {
    const { user, loading } = useAuth();
    const admin = user?.isAdmin ? user : null;
    const stats = useAdminStats(admin?.id ?? null);
    const curation = useCalendarAdmin(admin?.id ?? null);
    const moderation = useModerationAdmin(admin?.id ?? null);
    const curated = useCuratedListsAdmin(admin?.id ?? null);
    const refusal = [curation, stats, moderation, curated]
        .find(resource => resource.error !== null && resource.errorIsPermanent)?.error ?? null;

    let calendar: React.ReactNode;
    if (curation.error !== null) {
        calendar = (
            <div className="flex flex-col items-center gap-4 py-24 text-center">
                <p className="admin-error" role="alert">{curation.error}</p>
                <button type="button" className="admin-btn" onClick={curation.reload}>Try again</button>
            </div>
        );
    } else if (curation.data === null) {
        calendar = <AdminSkeleton label="Loading the calendar's data…" />;
    } else {
        calendar = (
            <>
                <CuratedEventsCard
                    events={curation.data.events}
                    addEvent={curation.addEvent}
                    replaceEvent={curation.replaceEvent}
                    removeEvent={curation.removeEvent}
                />
                <ShowcaseNamesCard
                    names={curation.data.names}
                    addName={curation.addName}
                    removeName={curation.removeName}
                />
                <ComingSoonPicksCard
                    picks={curation.data.picks}
                    setPick={curation.setPick}
                    removePick={curation.removePick}
                    reload={curation.reload}
                    reloading={curation.loading}
                />
            </>
        );
    }

    let body: React.ReactNode;
    if (loading) {
        body = <AdminSkeleton label="Loading the admin page…" />;
    } else if (!user) {
        body = <Notice>Sign in to use this page.</Notice>;
    } else if (!admin) {
        body = <Notice>Only an admin can use this page.</Notice>;
    } else if (refusal !== null) {
        // Retrying cannot turn a refusal into an answer, so it is not offered.
        body = (
            <div className="flex flex-col items-center gap-4 py-24 text-center">
                <p className="admin-error" role="alert">{refusal}</p>
            </div>
        );
    } else {
        body = (
            <>
                <AdminStatsCard stats={stats.data} error={stats.error} reload={stats.reload} />
                {/* Ahead of the calendar: it is the part that waits on somebody, and the calendar does not. */}
                <div className="mt-6">
                    <ModerationCard moderation={moderation} />
                </div>
                <div className="mt-6">{calendar}</div>
                <div className="mt-14"><CuratedListCard curated={curated} /></div>
            </>
        );
    }

    return (
        <div className="min-h-screen">
            {/* The band every other page opens with, so this one reads as part of the same site. */}
            <PageHeader
                title="Admin"
                width="4xl"
                description="What members do, counted; what readers reported; the release calendar's hand-kept dates and the showcases it shows from IGDB; and the site's own lists."
            />
            <div className="max-w-4xl mx-auto px-4 sm:px-6 lg:px-8 py-8">{body}</div>
        </div>
    );
}

export default AdminPage;
