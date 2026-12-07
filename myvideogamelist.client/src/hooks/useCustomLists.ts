import { useContext } from 'react';
import { CustomListsContext, type CustomListsContextValue } from '@/contexts/CustomListsContext';

/** The reader's own lists (`CustomListsProvider`). */
export function useCustomLists(): CustomListsContextValue {
    const ctx = useContext(CustomListsContext);
    if (!ctx) throw new Error('useCustomLists must be used within CustomListsProvider');
    return ctx;
}
