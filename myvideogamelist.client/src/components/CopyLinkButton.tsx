import { useEffect, useRef, useState } from 'react';

interface CopyLinkButtonProps {
    /** The page's address on this site, from its root: `/u/…/lists/…`. Made whole from the reader's own origin. */
    path: string;
    /** What is being copied, for the button's name: "Copy the link to Co-op worth finishing". */
    label: string;
    className?: string;
}

/** How long "Copied" stays before the button reads as it did. */
const SAID_FOR_MS = 2500;

/**
 * "Copy link": the page's whole address put on the reader's clipboard (`specs/custom-lists.md` §15, the site's
 * first). The address is made in the press from the page's own origin, so it is the one the reader is on, and
 * the button is drawn in the server's HTML like any other, since nothing about it depends on the reader.
 *
 * The outcome is said in a polite live region beside it, since the button's own words changing is not
 * announced; a clipboard the browser refuses — an insecure origin, a denied permission — says so, and the
 * address bar is still the way to the link.
 */
export function CopyLinkButton({ path, label, className = '' }: CopyLinkButtonProps) {
    const [said, setSaid] = useState<'copied' | 'failed' | null>(null);
    const timer = useRef<number | null>(null);

    useEffect(() => () => {
        if (timer.current !== null) window.clearTimeout(timer.current);
    }, []);

    const copy = async () => {
        if (timer.current !== null) window.clearTimeout(timer.current);
        try {
            await navigator.clipboard.writeText(new URL(path, window.location.origin).toString());
            setSaid('copied');
        } catch {
            setSaid('failed');
        }
        timer.current = window.setTimeout(() => setSaid(null), SAID_FOR_MS);
    };

    return (
        <span className="inline-flex items-center gap-2">
            <button type="button" onClick={() => void copy()} aria-label={label} className={`btn-outline inline-flex items-center gap-1.5 px-3 py-1.5 text-sm ${className}`}>
                <svg className="w-4 h-4" fill="none" stroke="currentColor" viewBox="0 0 24 24" aria-hidden="true">
                    <path strokeLinecap="round" strokeLinejoin="round" strokeWidth={2} d="M13.828 10.172a4 4 0 00-5.656 0l-4 4a4 4 0 105.656 5.656l1.102-1.101m-.758-4.899a4 4 0 005.656 0l4-4a4 4 0 00-5.656-5.656l-1.1 1.1" />
                </svg>
                {said === 'copied' ? 'Copied' : 'Copy link'}
            </button>
            <span role="status" aria-live="polite" className={said === 'failed' ? 'text-xs text-danger-300' : 'sr-only'}>
                {said === 'copied' ? 'The link is on your clipboard.' : said === 'failed' ? 'Your browser would not copy it. The address bar has the link.' : ''}
            </span>
        </span>
    );
}
