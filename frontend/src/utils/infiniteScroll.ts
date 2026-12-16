import { ImageOrderBy } from '../types';
import { getEnv } from './env';

export type InfiniteScrollMode = 'none' | 'random' | 'all';

export function getInfiniteScrollMode(): InfiniteScrollMode {
  const configured = getEnv('VITE_GALLERY_INFINITE_SCROLL')?.trim().toLowerCase();
  if (configured === 'none' || configured === 'random' || configured === 'all') {
    return configured;
  }

  return 'random';
}

export function shouldUseInfiniteScroll(mode: InfiniteScrollMode, orderBy?: ImageOrderBy): boolean {
  return mode === 'all' || (mode === 'random' && orderBy === ImageOrderBy.Random);
}
