import { useSyncExternalStore } from 'react';
import facebookMark from '@/assets/sign-in/facebook.svg?no-inline';
import googleMark from '@/assets/sign-in/google.svg?no-inline';
import { useSignInProviders } from '@/hooks/useSignInProviders';
import { providerStart } from '@/lib/signIn';
import './ProviderButtons.css';

/**
 * Each provider's mark, as its owner publishes it: a file of theirs, drawn as an image and never restyled,
 * which their guidelines forbid (ADR 0113 §8). Not inlined, so that the document's image policy sees it as
 * this origin's, which it admits.
 */
const MARKS: Readonly<Record<string, string>> = { google: googleMark, facebook: facebookMark };

/**
 * Where the reader is, read as the buttons draw: a dialog is drawn only in the browser, over whatever page is
 * open, and redrawn as its own state changes, which reads this again. The server's answer is the home page.
 */
const noChange = () => () => {};
const ON_THE_SERVER = { pathname: '/', search: '' };
const onTheServer = () => ON_THE_SERVER;
let lastPlace = ON_THE_SERVER;
function whereThisPageIs() {
    const { pathname, search } = window.location;
    // The same object while the address is the same, as useSyncExternalStore needs of a snapshot.
    if (lastPlace.pathname !== pathname || lastPlace.search !== search) lastPlace = { pathname, search };
    return lastPlace;
}

/**
 * A button for each provider this deployment offers, and the line that sets them apart from the form below
 * them; nothing at all where none is offered (ADR 0113).
 *
 * Links rather than buttons, because each one is a navigation: to the API, then to the provider, and back. A
 * provider's page takes the whole tab, so nothing here waits on it.
 */
export function ProviderButtons({ remember = false }: { remember?: boolean }) {
    const providers = useSignInProviders();
    const here = useSyncExternalStore(noChange, whereThisPageIs, onTheServer);

    if (providers.length === 0) return null;

    return (
        <div className="provider-buttons">
            {providers.map(provider => (
                <a
                    key={provider.id}
                    href={providerStart(provider.id, here.pathname, here.search, remember)}
                    className="provider-button"
                    data-provider={provider.id}
                >
                    {MARKS[provider.id] !== undefined && (
                        <img src={MARKS[provider.id]} alt="" width={20} height={20} className="provider-mark" />
                    )}
                    <span>Continue with {provider.name}</span>
                </a>
            ))}
            <div className="provider-or" role="separator" aria-label="or">
                <span aria-hidden="true">or</span>
            </div>
        </div>
    );
}
