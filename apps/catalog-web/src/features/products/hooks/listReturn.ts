import { useLocation } from 'react-router';

interface ListReturnState {
  listSearch?: string;
}

export function listReturnState(listSearch: string): ListReturnState {
  return { listSearch };
}

export function useListSearch(): string {
  const { state } = useLocation() as { state: ListReturnState | null };
  return state?.listSearch ?? '';
}
