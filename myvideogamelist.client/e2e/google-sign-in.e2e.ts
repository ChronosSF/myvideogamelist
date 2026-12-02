import { expect, test } from '@playwright/test';
import { newUserName } from './accounts';
import { GOOGLE, loopback, PORTS, SITE } from './stand-ins';

/**
 * Signing up with Google (ADR 0113), over the production shape and the stand-in for Google: the button the
 * API's list of providers draws, the challenge, the callback under `/api/` through the stand-in for the edge,
 * the page that asks for a name, and a session that is still there after a reload.
 */
test('a new account made with Google chooses its name, is signed in, and stays signed in after a reload', async ({ page }) => {
    const google = loopback(PORTS.igdb);

    // The browser reaches the stand-in for the edge, and Google's consent page, which here is the stand-in's.
    await page.context().route(url => url.origin !== SITE && url.origin !== google, route => route.abort('blockedbyclient'));

    const userName = newUserName('e2g_');
    const email = `${userName}@gmail.com`;

    // Who the stand-in for Google signs in, told by the test, which nothing in the browser can do.
    const named = await fetch(`${google}${GOOGLE.next}`, {
        method: 'POST',
        body: JSON.stringify({ sub: `e2e-${userName}`, email }),
    });
    expect(named.status, 'what the stand-in for Google answered').toBe(204);

    await page.goto('/games');

    await test.step('continue with Google, and come back to choose a name', async () => {
        await page.getByRole('button', { name: 'Sign In' }).click();
        const dialog = page.getByRole('dialog', { name: 'Sign In' });
        await dialog.getByRole('link', { name: 'Continue with Google' }).click();

        await expect(page).toHaveURL(`${SITE}/continue-sign-in`);
        await expect(page.getByRole('heading', { name: 'Choose your username' })).toBeVisible();
        await expect(page.getByText(email)).toBeVisible();
    });

    await test.step('make the account, and land where the sign-in began', async () => {
        await page.getByLabel('Username').fill(userName);
        const made = page.waitForResponse(response =>
            response.request().method() === 'POST'
            && new URL(response.url()).pathname === '/api/auth/external/account');
        await page.getByRole('button', { name: 'Create account' }).click();
        expect((await made).status(), 'what the API answered the new account').toBe(200);

        await expect(page).toHaveURL(`${SITE}/games`);
        await expect(page.getByRole('button', { name: 'User menu' })).toBeVisible();
    });

    await test.step('reload, still signed in', async () => {
        await page.reload();
        await expect(page.getByRole('button', { name: 'User menu' })).toBeVisible();
    });
});
