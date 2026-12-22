import { type RouteConfig, index, route } from '@react-router/dev/routes';

export default [
    index('pages/HomePage.tsx'),
    route('games', 'pages/GamesPage.tsx'),
    // The game, and the reader's own record of it, as two tabs under one hero (ADR 0084). The second is
    // an address of its own so that the lists, and a hint anywhere, can link straight to it.
    route('games/:id', 'pages/GamePage.tsx', [
        index('pages/GameOverviewPage.tsx'),
        route('yours', 'pages/GameYoursPage.tsx'),
    ]),
    // The reader's games by status, and their own lists, as tabs (`specs/custom-lists.md` §7). The owner edits a
    // list here, where nothing is kept at the edge; its published page is `/list/…`, below.
    route('lists', 'pages/ListsLayout.tsx', [
        index('pages/ListsPage.tsx'),
        route('own', 'pages/OwnListsPage.tsx'),
        route('own/:listId', 'pages/OwnListPage.tsx'),
    ]),
    route('wishlist', 'pages/WishlistPage.tsx'),
    route('news', 'pages/NewsPage.tsx'),
    // The reader's tracking and their settings, as two tabs (ADR 0084).
    route('user', 'pages/UserPage.tsx', [
        index('pages/UserTrackingPage.tsx'),
        route('settings', 'pages/UserSettingsPage.tsx'),
    ]),

    // The rules for using the site, linked from the footer on every page (issue 141).
    route('terms', 'pages/TermsPage.tsx'),
    // What the site keeps about a person and why, and its two cookies, linked beside the terms.
    route('privacy', 'pages/PrivacyPage.tsx'),

    // Where the link in a confirmation email leads. The account and token follow the `#`, which no
    // request ever carries; the page reads them and posts them to the API (ADR 0089).
    route('confirm-email', 'pages/ConfirmEmailPage.tsx'),

    // Where the link in a password reset email leads, built the same way (ADR 0090).
    route('reset-password', 'pages/ResetPasswordPage.tsx'),

    // Where a sign-in through a provider ends when it needs the reader: a name for a new account, or a
    // password to link one. A failure's word follows the `#`, which no request carries (ADR 0113).
    route('continue-sign-in', 'pages/ContinueSignInPage.tsx'),

    // What is coming for the user's games, a month at a time. The month is a query parameter rather
    // than a path segment, so that `/calendar` is always the month it opens on.
    route('calendar', 'pages/CalendarPage.tsx'),

    // Bringing a library across from another tracker. The job id is in the URL rather than in
    // component state so that a review survives closing the tab — §C4 asks for exactly that, and
    // the alternative is somebody losing a 600-row review to a stray navigation.
    route('import', 'pages/ImportPage.tsx'),
    route('import/:jobId', 'pages/ImportReviewPage.tsx'),

    // The release calendar's hand-kept data. Linked from the navbar only for an admin, and guarded by
    // the API's policy rather than by that — see the release calendar spec, §7.
    route('admin', 'pages/AdminPage.tsx'),

    // Somebody else's profile, at its public id and then its username (ADR 0096). Only the id is looked
    // up: it never changes and is never another account's, so a rename breaks no link and hands none to
    // whoever claims the old name. The name is for people to read, and any other name, or none, is
    // redirected to the one the profile has now. One segment after `/u/` is always an id, never a name.
    route('u/:publicId/:userName?', 'pages/ProfilePage.tsx'),

    // A published custom list, at a short address of its own: the link people share (ADR 0117). Only the id is
    // looked up, and any other name, or none, is redirected to the one it has now. `/list/…`, not `/lists…`,
    // which the edge passes through uncached: this page is kept like any other, and its withdrawals name it.
    route('list/:listId/:listName?', 'pages/CustomListPage.tsx'),

    // What a crawler reads rather than a person. Resource routes: a loader and no component, so
    // each returns its own Response and none passes through `entry.server.tsx`. Routes rather than
    // files in `public/`, because what they say depends on the deployment answering — see
    // `docs/decisions/0036-*`.
    route('robots.txt', 'resources/robotsTxt.ts'),
    route('sitemap.xml', 'resources/sitemapIndex.ts'),
    route('sitemaps/:file', 'resources/sitemapFile.ts'),

    // Which commit this server was built from, for whoever is asking what is live. The API answers
    // the same question at /api/version, under /api/ so that the two never collide (ADR 0059).
    route('version', 'resources/version.ts'),

    // Anything else renders the root ErrorBoundary as a 404.
    route('*', 'pages/NotFoundPage.tsx'),
] satisfies RouteConfig;
