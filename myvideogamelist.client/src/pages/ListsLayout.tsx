import { Outlet } from 'react-router';
import { PageHeader } from '@/components/PageHeader';
import { type PageTab, PageTabs } from '@/components/PageTabs';
import { PRIVATE_NO_STORE } from '@/lib/cache';

/**
 * Everything under `/lists` is the signed-in reader's own. Stated here as well as by each tab, so that a tab
 * added later inherits it rather than the root's default by accident.
 */
export function headers() {
    return { 'Cache-Control': PRIVATE_NO_STORE };
}

/**
 * The tabs of `/lists` (`specs/custom-lists.md` §7): the five statuses, and the reader's own lists. A third,
 * members' lists, comes with the browser in the third step. Each is an address of its own, as the game page's
 * and the profile's tabs are (ADR 0084), so a link and the back button can name each. The labels are the
 * spec's working ones (§17).
 */
const TABS: PageTab[] = [
    { to: '/lists', label: 'By status', end: true },
    { to: '/lists/own', label: 'Your own' },
];

/**
 * The page's name, then its tabs, then the tab. Signed out, each tab says what signing in would show under
 * the tabs, so the way between them is there for a visitor too.
 */
export function ListsLayout() {
    return (
        <div className="min-h-screen">
            <PageHeader title="My Lists" description="Your games by where they stand, and lists of your own." />
            <PageTabs label="Lists" tabs={TABS} />
            <Outlet />
        </div>
    );
}

export default ListsLayout;
