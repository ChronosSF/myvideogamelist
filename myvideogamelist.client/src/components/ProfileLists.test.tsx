import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { ProfileLists } from '@/components/ProfileLists';

const OWNER = { publicId: 'b4kz9q2mxw7c', userName: 'alex' };

describe('ProfileLists', () => {
    it('draws nothing for somebody who published no list', () => {
        const { container } = render(<MemoryRouter><ProfileLists owner={OWNER} count={0} lists={null} /></MemoryRouter>);

        expect(container).toBeEmptyDOMElement();
    });

    it('links each published list to its own page, with how many games it holds', () => {
        render(
            <MemoryRouter>
                <ProfileLists
                    owner={OWNER}
                    count={1}
                    lists={{
                        userName: 'alex',
                        lists: [{
                            listId: 'q9bdkhz2mx7c', name: 'Co-op worth finishing', description: 'For two.', isRanked: true,
                            publishedAt: '2026-12-01T12:00:00Z', games: 12, covers: [],
                        }],
                    }}
                />
            </MemoryRouter>,
        );

        expect(screen.getByRole('link', { name: 'Co-op worth finishing' }))
            .toHaveAttribute('href', '/u/b4kz9q2mxw7c/alex/lists/q9bdkhz2mx7c/co-op-worth-finishing');
        expect(screen.getByText('12 games · Ranked')).toBeInTheDocument();
    });

    it('says the lists could not be shown, rather than that there are none, when their request failed', () => {
        render(<MemoryRouter><ProfileLists owner={OWNER} count={2} lists={null} /></MemoryRouter>);

        expect(screen.getByText('alex has published 2 lists, but they could not be loaded just now.')).toBeInTheDocument();
    });
});
