/**
 * Use pre-generated WebP thumbnails stored in SeaweedFS.
 * Cards and previews share the single 640-pixel thumbnail.
 * Original image URLs remain unchanged in the API.
 */

import { getEnv } from './env';

function thumbnail(url: string, isAnimated: boolean): string {
    if (isAnimated) return url;

    try {
        const u = new URL(url);
        const cdnBaseUrl = getEnv('VITE_CDN_URL');

        if (!cdnBaseUrl) return url;

        const cdn = new URL(cdnBaseUrl);

        // Only use thumbnails for images from our CDN.
        if (u.origin !== cdn.origin) {
            return url;
        }

        // Do not transform already-generated thumbnails.
        if (u.pathname.startsWith('/thumbs/')) {
            return url;
        }

        return u.origin + '/thumbs' + u.pathname + '.webp';
    } catch {
        return url;
    }
}

export const imgCard = (url: string, isAnimated = false): string => thumbnail(url, isAnimated);

// Kept as an alias for callers; previews now use the same 640-pixel thumbnail.
export const imgPreview = imgCard;
