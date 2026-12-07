import { beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMemoryRouter, RouterProvider } from 'react-router';
import { Navbar } from '@/components/Navbar';
import { AuthDialogProvider } from '@/contexts/AuthDialogProvider';
import type { AuthContextValue } from '@/contexts/AuthContext';
import type { UserProfile } from '@/types/auth';
import { userProfile } from '@/test/factories';

/**
 * Auth, mocked rather than provided: the real provider fetches, and the navbar only reads what it
 * holds.
 *
 * One module-level object handed back on every call, never a fresh literal — a new object per
 * render re-runs any effect depending on it, which ends in a heap crash rather than an assertion
 * failure. Each test sets `user` and `loading` for the moment it is about.
 */
const auth: AuthContextValue = {
    user: null,
    loading: true,
    login: vi.fn(async () => {}),
    register: vi.fn(async () => ({ emailSent: true })),
    resendConfirmation: vi.fn(async () => {}),
    confirmEmail: vi.fn(async () => {}),
    requestPasswordReset: vi.fn(async () => {}),
    resetPassword: vi.fn(async () => {}),
    logout: vi.fn(async () => {}),
    updateUserName: vi.fn(async () => {}),
    updateProfileVisibility: vi.fn(async () => {}),
    updateProfileDetails: vi.fn(async () => {}),
    updateLook: vi.fn(async () => {}),
    deleteAccount: vi.fn(async () => {}),
};

vi.mock('@/hooks/useAuth', () => ({ useAuth: () => auth }));

const ALEX: UserProfile = userProfile();

/** A picture on one of the avatar hosts, as `/api/auth/me` carries it. */
const PICTURE = 'https://avatars.githubusercontent.com/u/9919?v=4';

/** `/api/auth/me` has come back, with an account or with nobody. */
function authAnswered(user: UserProfile | null) {
    auth.user = user;
    auth.loading = false;
}

/** A data router rather than MemoryRouter, so a test can navigate without touching the navbar. */
function renderNavbar(path = '/') {
    const router = createMemoryRouter([{ path: '*', element: <AuthDialogProvider><Navbar /></AuthDialogProvider> }], { initialEntries: [path] });
    render(<RouterProvider router={router} />);
    return router;
}

/**
 * The main menu's button, and the panel it says it controls. Found through `aria-controls` because
 * that is the relationship under test: jsdom applies no stylesheet, so the bar's own copy of the
 * links is on screen here too.
 */
function mainMenu() {
    const button = screen.getByRole('button', { name: 'Main menu' });
    const panel = document.getElementById(button.getAttribute('aria-controls') ?? '');
    if (!panel) throw new Error('The main menu button controls nothing.');
    return { button, panel };
}

function linkNames(panel: HTMLElement) {
    return within(panel).getAllByRole('link').map(link => link.textContent);
}

beforeEach(() => {
    // Where every visit starts, the server render included: nobody known yet.
    auth.user = null;
    auth.loading = true;
});

describe('Navbar before auth has answered', () => {
    it('shows neither the sign-in buttons nor the user menu', () => {
        // The server render is always in this state, so the first client render is too. Offering a
        // signed-in visitor Sign In and then swapping it for their avatar is the flash this prevents.
        renderNavbar();

        expect(screen.queryByRole('button', { name: 'Sign In' })).not.toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'Sign Up' })).not.toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'User menu' })).not.toBeInTheDocument();
    });

    it('holds back the Wishlist, Calendar and News links, and only those', () => {
        // Queried on the whole bar rather than within the navigation landmark: there are two of
        // those, the bar's row and the main menu's panel, and a closed panel is `hidden`, so only
        // the row's links are on screen.
        renderNavbar();

        expect(screen.getByRole('link', { name: 'Lists' })).toHaveAttribute('href', '/lists');
        expect(screen.queryByRole('link', { name: 'Wishlist' })).not.toBeInTheDocument();
        expect(screen.queryByRole('link', { name: 'Calendar' })).not.toBeInTheDocument();
        expect(screen.queryByRole('link', { name: 'News' })).not.toBeInTheDocument();
    });
});

describe('Navbar once auth has answered', () => {
    it('offers a signed-out visitor Sign In and Sign Up', () => {
        authAnswered(null);
        renderNavbar();

        expect(screen.getByRole('button', { name: 'Sign In' })).toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'Sign Up' })).toBeInTheDocument();
        expect(screen.queryByRole('button', { name: 'User menu' })).not.toBeInTheDocument();
        expect(screen.queryByRole('link', { name: 'Wishlist' })).not.toBeInTheDocument();
        expect(screen.queryByRole('link', { name: 'Calendar' })).not.toBeInTheDocument();
        expect(screen.queryByRole('link', { name: 'News' })).not.toBeInTheDocument();
    });

    it('shows a signed-in user their menu and the Wishlist, Calendar and News links', () => {
        authAnswered(ALEX);
        renderNavbar();

        expect(screen.getByRole('button', { name: 'User menu' })).toBeInTheDocument();
        expect(screen.getByRole('link', { name: 'Wishlist' })).toHaveAttribute('href', '/wishlist');
        expect(screen.getByRole('link', { name: 'Calendar' })).toHaveAttribute('href', '/calendar');
        expect(screen.getByRole('link', { name: 'News' })).toHaveAttribute('href', '/news');
        expect(screen.queryByRole('button', { name: 'Sign In' })).not.toBeInTheDocument();
    });
});

describe('Navbar main menu', () => {
    it('starts collapsed', () => {
        authAnswered(null);
        renderNavbar();
        const { button, panel } = mainMenu();

        expect(button).toHaveAttribute('aria-expanded', 'false');
        expect(panel).not.toBeVisible();
    });

    it('opens from the keyboard, as the first stop in the page', async () => {
        authAnswered(null);
        const actor = userEvent.setup();
        renderNavbar();
        const { button, panel } = mainMenu();

        await actor.tab();
        expect(button).toHaveFocus();

        await actor.keyboard('{Enter}');

        expect(button).toHaveAttribute('aria-expanded', 'true');
        expect(panel).toBeVisible();
    });

    it('opens to the same links as the bar, with no wishlist for a visitor', async () => {
        authAnswered(null);
        const actor = userEvent.setup();
        renderNavbar();
        const { button, panel } = mainMenu();

        await actor.click(button);

        expect(button).toHaveAttribute('aria-expanded', 'true');
        expect(panel).toBeVisible();
        expect(linkNames(panel)).toEqual(['Home', 'Games', 'Lists']);
    });

    it('offers the wishlist, the calendar and the news once signed in', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();
        const { button, panel } = mainMenu();

        await actor.click(button);

        expect(linkNames(panel)).toEqual(['Home', 'Games', 'Lists', 'Wishlist', 'Calendar', 'News']);
    });

    it('marks the page you are on', async () => {
        authAnswered(null);
        const actor = userEvent.setup();
        renderNavbar('/games');
        const { button, panel } = mainMenu();

        await actor.click(button);

        expect(within(panel).getByRole('link', { name: 'Games' })).toHaveAttribute('aria-current', 'page');
        expect(within(panel).getByRole('link', { name: 'Home' })).not.toHaveAttribute('aria-current');
    });

    it('closes once a link is followed', async () => {
        authAnswered(null);
        const actor = userEvent.setup();
        const router = renderNavbar();
        const { button, panel } = mainMenu();

        await actor.click(button);
        await actor.click(within(panel).getByRole('link', { name: 'Games' }));

        expect(router.state.location.pathname).toBe('/games');
        expect(button).toHaveAttribute('aria-expanded', 'false');
    });

    it('closes on Escape and hands focus back to its button', async () => {
        authAnswered(null);
        const actor = userEvent.setup();
        renderNavbar();
        const { button, panel } = mainMenu();

        await actor.click(button);
        await actor.tab();
        expect(within(panel).getByRole('link', { name: 'Home' })).toHaveFocus();

        await actor.keyboard('{Escape}');

        expect(button).toHaveAttribute('aria-expanded', 'false');
        expect(button).toHaveFocus();
    });

    it('closes when focus moves past its last link', async () => {
        // Otherwise a keyboard user carries on into the page with the panel still covering it.
        authAnswered(null);
        const actor = userEvent.setup();
        renderNavbar();
        const { button, panel } = mainMenu();

        await actor.click(button);
        await actor.tab();
        await actor.tab();
        await actor.tab();
        expect(within(panel).getByRole('link', { name: 'Lists' })).toHaveFocus();

        await actor.tab();

        expect(screen.getByRole('link', { name: 'MyVideoGameList' })).toHaveFocus();
        expect(button).toHaveAttribute('aria-expanded', 'false');
    });

    it('closes when the scrim is tapped', async () => {
        // The only page-level way to dismiss the panel. Queried by class for the same reason as the
        // user menu's layer: it is presentational, with no role of its own.
        authAnswered(null);
        const actor = userEvent.setup();
        renderNavbar();
        const { button, panel } = mainMenu();

        await actor.click(button);
        const scrim = document.querySelector<HTMLElement>('.navbar-scrim');
        expect(scrim).toBeInTheDocument();

        await actor.click(scrim!);

        expect(button).toHaveAttribute('aria-expanded', 'false');
        expect(panel).not.toBeVisible();
        expect(document.querySelector('.navbar-scrim')).not.toBeInTheDocument();
    });

    it('closes when the page changes under it, and stays closed coming back', async () => {
        // A back-swipe: nothing in the menu is touched and no focus moves. Coming back to the page
        // it was opened on is the case a comparison against the opening location would get wrong.
        authAnswered(null);
        const actor = userEvent.setup();
        const router = renderNavbar();
        const { button } = mainMenu();

        await actor.click(button);
        await act(() => router.navigate('/games'));

        expect(button).toHaveAttribute('aria-expanded', 'false');

        await act(() => router.navigate(-1));

        expect(router.state.location.pathname).toBe('/');
        expect(button).toHaveAttribute('aria-expanded', 'false');
    });
});

describe('Navbar search', () => {
    it('is on the bar for a signed-out visitor too, as a form that searches the browse page', () => {
        authAnswered(null);
        renderNavbar();

        const box = screen.getByRole('combobox', { name: 'Search games' });
        expect(box.closest('form')).toHaveAttribute('action', '/games');
        expect(screen.getByRole('search')).toContainElement(box);
    });

    it('never shares the screen with the main menu or the user menu', () => {
        // fireEvent rather than userEvent, for the reason the user menu's test gives: Safari moves
        // no focus on a click, so a focus-out close cannot be what closes the others.
        authAnswered(ALEX);
        renderNavbar();
        const search = screen.getByRole('button', { name: 'Search' });
        const { button: mainMenuButton } = mainMenu();
        const userButton = screen.getByRole('button', { name: 'User menu' });

        fireEvent.click(search);
        expect(search).toHaveAttribute('aria-expanded', 'true');

        fireEvent.click(mainMenuButton);
        expect(search).toHaveAttribute('aria-expanded', 'false');
        expect(mainMenuButton).toHaveAttribute('aria-expanded', 'true');

        fireEvent.click(search);
        expect(mainMenuButton).toHaveAttribute('aria-expanded', 'false');
        expect(search).toHaveAttribute('aria-expanded', 'true');

        fireEvent.click(userButton);
        expect(search).toHaveAttribute('aria-expanded', 'false');
        expect(userButton).toHaveAttribute('aria-expanded', 'true');

        fireEvent.click(search);
        expect(userButton).toHaveAttribute('aria-expanded', 'false');
        expect(search).toHaveAttribute('aria-expanded', 'true');
    });

    it('closes when the scrim is tapped', async () => {
        authAnswered(null);
        const actor = userEvent.setup();
        renderNavbar();
        const search = screen.getByRole('button', { name: 'Search' });

        await actor.click(search);
        const scrim = document.querySelector<HTMLElement>('.navbar-scrim');
        expect(scrim).toBeInTheDocument();

        await actor.click(scrim!);

        expect(search).toHaveAttribute('aria-expanded', 'false');
        expect(document.querySelector('.navbar-scrim')).not.toBeInTheDocument();
    });

    it('closes when the page changes under it', async () => {
        authAnswered(null);
        const actor = userEvent.setup();
        const router = renderNavbar();
        const search = screen.getByRole('button', { name: 'Search' });

        await actor.click(search);
        await act(() => router.navigate('/games'));

        expect(search).toHaveAttribute('aria-expanded', 'false');
    });

    it('drops the panel when the window widens to where the box sits in the bar', async () => {
        // The setup's stand-in never matches and never changes, so this one is a query that can be
        // made to match, and that tells whoever listens when it does.
        let wide = false;
        const listeners = new Set<() => void>();
        const standIn = window.matchMedia;
        window.matchMedia = (query: string) => ({
            get matches() { return query === '(width >= 64rem)' && wide; },
            media: query,
            onchange: null,
            addEventListener: (_type: string, listener: () => void) => listeners.add(listener),
            removeEventListener: (_type: string, listener: () => void) => listeners.delete(listener),
            dispatchEvent: () => false,
            addListener: () => {},
            removeListener: () => {},
        }) as unknown as MediaQueryList;

        try {
            authAnswered(null);
            const actor = userEvent.setup();
            renderNavbar();
            const search = screen.getByRole('button', { name: 'Search' });
            await actor.click(search);
            expect(search).toHaveAttribute('aria-expanded', 'true');

            wide = true;
            act(() => listeners.forEach(listener => listener()));

            expect(search).toHaveAttribute('aria-expanded', 'false');
            expect(document.querySelector('.navbar-scrim')).not.toBeInTheDocument();
        } finally {
            window.matchMedia = standIn;
        }
    });
});

describe('Navbar user menu', () => {
    it('is a popup button that reports whether it is open', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();
        const button = screen.getByRole('button', { name: 'User menu' });

        expect(button).toHaveAttribute('aria-haspopup', 'true');
        expect(button).toHaveAttribute('aria-expanded', 'false');

        await actor.click(button);

        expect(button).toHaveAttribute('aria-expanded', 'true');
        // Named by the handle over its items, which is not one of them.
        const menu = screen.getByRole('menu', { name: '@alex' });
        expect(within(menu).getByRole('menuitem', { name: 'My Profile' })).toHaveAttribute('href', '/user');
        // The profile's Settings tab, an address of its own (ADR 0084).
        expect(within(menu).getByRole('menuitem', { name: 'Settings' })).toHaveAttribute('href', '/user/settings');
        expect(within(menu).getByRole('menuitem', { name: 'Sign Out' })).toBeInTheDocument();
    });

    it('takes focus to its first item as it opens, and the arrows, Home and End go round its items', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();

        await actor.click(screen.getByRole('button', { name: 'User menu' }));
        const item = (name: string) => screen.getByRole('menuitem', { name });
        expect(item('My Profile')).toHaveFocus();

        await actor.keyboard('{ArrowDown}');
        expect(item('Settings')).toHaveFocus();
        await actor.keyboard('{End}');
        expect(item('Sign Out')).toHaveFocus();
        await actor.keyboard('{ArrowDown}');
        expect(item('My Profile')).toHaveFocus();
        await actor.keyboard('{ArrowUp}');
        expect(item('Sign Out')).toHaveFocus();
        await actor.keyboard('{Home}');
        expect(item('My Profile')).toHaveFocus();
    });

    it('keeps its items out of the tab order, so Tab leaves it, and closes once focus has left', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();
        // The page after the bar, where Tab goes next.
        const after = document.body.appendChild(document.createElement('button'));
        after.textContent = 'After the bar';
        const button = screen.getByRole('button', { name: 'User menu' });

        try {
            await actor.click(button);
            for (const item of screen.getAllByRole('menuitem')) expect(item).toHaveAttribute('tabindex', '-1');

            await actor.tab();

            expect(after).toHaveFocus();
            expect(button).toHaveAttribute('aria-expanded', 'false');
            expect(screen.queryByRole('menu')).not.toBeInTheDocument();
        } finally {
            after.remove();
        }
    });

    it('closes on Shift+Tab from an item, with focus back on its button', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();
        const button = screen.getByRole('button', { name: 'User menu' });

        await actor.click(button);
        await actor.keyboard('{ArrowDown}');
        await actor.tab({ shift: true });

        expect(button).toHaveFocus();
        expect(button).toHaveAttribute('aria-expanded', 'false');
        expect(screen.queryByRole('menu')).not.toBeInTheDocument();
    });

    it('closes when its button is pressed again, though focus was in the menu', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();
        const button = screen.getByRole('button', { name: 'User menu' });

        await actor.click(button);
        expect(screen.getByRole('menuitem', { name: 'My Profile' })).toHaveFocus();
        await actor.click(button);

        expect(button).toHaveAttribute('aria-expanded', 'false');
        expect(screen.queryByRole('menu')).not.toBeInTheDocument();
    });

    it('opens from its button on ↓ at its first item and on ↑ at its last', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();
        const button = screen.getByRole('button', { name: 'User menu' });

        button.focus();
        await actor.keyboard('{ArrowDown}');
        expect(button).toHaveAttribute('aria-expanded', 'true');
        expect(screen.getByRole('menuitem', { name: 'My Profile' })).toHaveFocus();

        await actor.keyboard('{Escape}');
        expect(button).toHaveFocus();
        await actor.keyboard('{ArrowUp}');
        expect(screen.getByRole('menuitem', { name: 'Sign Out' })).toHaveFocus();
    });

    it('closes on Escape from an item and hands focus back to its button', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();
        const button = screen.getByRole('button', { name: 'User menu' });

        await actor.click(button);
        await actor.keyboard('{ArrowDown}{Escape}');

        expect(screen.queryByRole('menu')).not.toBeInTheDocument();
        expect(button).toHaveAttribute('aria-expanded', 'false');
        expect(button).toHaveFocus();
    });

    it('wears the account\'s picture, asked for as the public profile asks for it', () => {
        // Through Avatar, so with no referrer and anonymously (ADR 0056). Found inside the button
        // rather than by a role: the picture is decorative and hidden from assistive technology,
        // and the button's label is what is read.
        authAnswered({ ...ALEX, avatarUrl: PICTURE });
        renderNavbar();
        const image = screen.getByRole('button', { name: 'User menu' }).querySelector('img');

        expect(image).toHaveAttribute('src', PICTURE);
        expect(image).toHaveAttribute('referrerpolicy', 'no-referrer');
        expect(image).toHaveAttribute('crossorigin', 'anonymous');
    });

    it('wears the handle\'s initial for an account with no picture', () => {
        authAnswered(ALEX);
        renderNavbar();
        const button = screen.getByRole('button', { name: 'User menu' });

        expect(button.querySelector('img')).toBeNull();
        expect(button).toHaveTextContent('A');
    });

    it('has no public page to offer for a private profile', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();

        await actor.click(screen.getByRole('button', { name: 'User menu' }));

        expect(screen.queryByRole('menuitem', { name: 'My public page' })).not.toBeInTheDocument();
    });

    it('links to the public page of a public profile', async () => {
        authAnswered({ ...ALEX, profileVisibility: 'public' });
        const actor = userEvent.setup();
        renderNavbar();

        await actor.click(screen.getByRole('button', { name: 'User menu' }));

        expect(screen.getByRole('menuitem', { name: 'My public page' })).toHaveAttribute('href', `/u/${ALEX.publicId}/alex`);
    });

    it('links an admin to the admin page', async () => {
        authAnswered({ ...ALEX, isAdmin: true });
        const actor = userEvent.setup();
        renderNavbar();

        await actor.click(screen.getByRole('button', { name: 'User menu' }));

        expect(screen.getByRole('menuitem', { name: 'Admin' })).toHaveAttribute('href', '/admin');
    });

    it('offers nobody else a link to the admin page', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();

        await actor.click(screen.getByRole('button', { name: 'User menu' }));

        expect(screen.queryByRole('menuitem', { name: 'Admin' })).not.toBeInTheDocument();
    });

    it('stays open on the reason when the sign-out does not happen', async () => {
        // Still signed in: closing the menu on nothing would read as the sign-out having worked.
        authAnswered(ALEX);
        vi.mocked(auth.logout).mockRejectedValueOnce(new Error('Could not sign you out. Please try again.'));
        const actor = userEvent.setup();
        const router = renderNavbar('/games');

        await actor.click(screen.getByRole('button', { name: 'User menu' }));
        await actor.click(screen.getByRole('menuitem', { name: 'Sign Out' }));

        expect(await screen.findByRole('alert')).toHaveTextContent('Could not sign you out. Please try again.');
        expect(screen.getByRole('menu')).toBeInTheDocument();
        expect(router.state.location.pathname).toBe('/games');

        // Closed, it takes the reason with it, so the next opening does not begin on an old failure.
        await actor.click(document.querySelector<HTMLElement>('.navbar-dropdown-overlay')!);
        await actor.click(screen.getByRole('button', { name: 'User menu' }));
        expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    });

    it('says it is signing out, and takes no second press, while the request is out', async () => {
        authAnswered(ALEX);
        let finish!: () => void;
        vi.mocked(auth.logout).mockImplementationOnce(() => new Promise<void>(resolve => { finish = resolve; }));
        const actor = userEvent.setup();
        renderNavbar('/games');

        await actor.click(screen.getByRole('button', { name: 'User menu' }));
        await actor.click(screen.getByRole('menuitem', { name: 'Sign Out' }));
        const item = screen.getByRole('menuitem', { name: 'Signing out…' });
        await actor.click(item);

        expect(item).toHaveAttribute('aria-disabled', 'true');
        expect(auth.logout).toHaveBeenCalledTimes(1);
        await act(async () => finish());
    });

    it('opens again on the reason when the refusal lands after the menu was closed', async () => {
        // Nothing else on screen would say the sign-out did not happen.
        authAnswered(ALEX);
        let refuse!: (error: Error) => void;
        vi.mocked(auth.logout).mockImplementationOnce(() => new Promise<void>((_, reject) => { refuse = reject; }));
        const actor = userEvent.setup();
        renderNavbar('/games');

        await actor.click(screen.getByRole('button', { name: 'User menu' }));
        await actor.click(screen.getByRole('menuitem', { name: 'Sign Out' }));
        await actor.click(document.querySelector<HTMLElement>('.navbar-dropdown-overlay')!);
        expect(screen.queryByRole('menu')).not.toBeInTheDocument();
        await act(async () => refuse(new Error('Could not sign you out. Please try again.')));

        expect(screen.getByRole('menu')).toBeInTheDocument();
        expect(screen.getByRole('alert')).toHaveTextContent('Could not sign you out. Please try again.');
    });

    it('takes the last reason down when the sign-out is tried again', async () => {
        // A second refusal is then a new alert, and is announced as one.
        authAnswered(ALEX);
        let refuse!: (error: Error) => void;
        vi.mocked(auth.logout)
            .mockRejectedValueOnce(new Error('Could not sign you out. Please try again.'))
            .mockImplementationOnce(() => new Promise<void>((_, reject) => { refuse = reject; }));
        const actor = userEvent.setup();
        renderNavbar('/games');

        await actor.click(screen.getByRole('button', { name: 'User menu' }));
        await actor.click(screen.getByRole('menuitem', { name: 'Sign Out' }));
        expect(await screen.findByRole('alert')).toBeInTheDocument();
        await actor.click(screen.getByRole('menuitem', { name: 'Sign Out' }));

        expect(screen.queryByRole('alert')).not.toBeInTheDocument();
        await act(async () => refuse(new Error('Could not sign you out. Please try again.')));
        expect(screen.getByRole('alert')).toBeInTheDocument();
    });

    it('closes and goes home once signed out', async () => {
        authAnswered(ALEX);
        const actor = userEvent.setup();
        const router = renderNavbar('/games');

        await actor.click(screen.getByRole('button', { name: 'User menu' }));
        await actor.click(screen.getByRole('menuitem', { name: 'Sign Out' }));

        expect(auth.logout).toHaveBeenCalledTimes(1);
        await waitFor(() => expect(router.state.location.pathname).toBe('/'));
        expect(screen.queryByRole('menu')).not.toBeInTheDocument();
    });

    it('closes when the page behind it is clicked', async () => {
        // The click-away layer covers the viewport only because the bar's blur sits on a
        // pseudo-element rather than on the bar, which would make the bar the containing block for
        // anything fixed inside it. Queried by class because the layer is presentational and has
        // no role to find it by. jsdom has no layout, so this holds the layer's presence and its
        // handler; that it lies over the page is the CSS half, checked in a browser.
        authAnswered(ALEX);
        const actor = userEvent.setup();
        renderNavbar();
        const button = screen.getByRole('button', { name: 'User menu' });

        await actor.click(button);
        const overlay = document.querySelector<HTMLElement>('.navbar-dropdown-overlay');
        expect(overlay).toBeInTheDocument();

        await actor.click(overlay!);

        expect(button).toHaveAttribute('aria-expanded', 'false');
        expect(screen.queryByRole('menu')).not.toBeInTheDocument();
        expect(document.querySelector('.navbar-dropdown-overlay')).not.toBeInTheDocument();
    });

    it('never shares the screen with the main menu', () => {
        // fireEvent rather than userEvent: Safari moves no focus on a click, so the main menu's
        // focus-out close cannot be what closes it here.
        authAnswered(ALEX);
        renderNavbar();
        const { button } = mainMenu();
        const userButton = screen.getByRole('button', { name: 'User menu' });

        fireEvent.click(button);
        fireEvent.click(userButton);

        expect(button).toHaveAttribute('aria-expanded', 'false');
        expect(userButton).toHaveAttribute('aria-expanded', 'true');

        fireEvent.click(button);

        expect(userButton).toHaveAttribute('aria-expanded', 'false');
        expect(button).toHaveAttribute('aria-expanded', 'true');
    });
});
