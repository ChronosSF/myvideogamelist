import type { ReactNode } from 'react';

interface ListEditorSectionProps {
    title: string;
    children: ReactNode;
}

/**
 * One section of a list's editor, `/lists/own/{listId}`: its title over a heavy rule, then what it holds.
 *
 * A third-level heading, because the page has two above it: the lists' own title, `ListsLayout`'s one `h1`,
 * and the list's name under it.
 */
export function ListEditorSection({ title, children }: ListEditorSectionProps) {
    return (
        <section className="rule-heavy pt-5 mt-10">
            <h3 className="type-display text-xl text-fg-strong mb-5">{title}</h3>
            {children}
        </section>
    );
}
