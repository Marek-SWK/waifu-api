import { getEnv } from './env';

const DEFAULT_MAX_UPLOAD_SIZE_MB = 10;

export function getMaxUploadSizeMb(): number {
  const configured = Number(getEnv('VITE_UPLOAD_MAX_SIZE_MB'));
  return Number.isFinite(configured) && configured > 0
    ? configured
    : DEFAULT_MAX_UPLOAD_SIZE_MB;
}
