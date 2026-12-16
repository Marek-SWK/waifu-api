import { useEffect, useState } from 'react';
import { useImages, useInfiniteImages } from '../hooks/useImages';
import { GalleryLayout } from '../components/layout/GalleryLayout';
import { useGalleryParams } from '../hooks/useGalleryParams';
import { useAlternativeSearch } from '../hooks/useAlternativeSearch';
import { useNsfwConsent } from '../hooks/useNsfwConsent';
import EmptyState from '../components/EmptyState';
import NsfwWarning from '../components/NsfwWarning';
import { ImageOrderBy, NsfwMode } from '../types';
import { getInfiniteScrollMode, shouldUseInfiniteScroll } from '../utils/infiniteScroll';
import { MetaTags } from '../hooks/useMetaTags';
import { isBot } from '../utils/bot';

const Gallery = () => {
    const { filters, page, setPage, searchParams, setSearchParams, isNsfw } = useGalleryParams();
    const { showWarning: showNsfwWarning, setShowWarning: setShowNsfwWarning, grantConsent, hasConsent } = useNsfwConsent(false);
    const [randomSeed, setRandomSeed] = useState(() => Math.floor(Math.random() * 0x7fffffff) + 1);
    const isRandom = filters.orderBy === ImageOrderBy.Random;
    const isInfiniteScroll = shouldUseInfiniteScroll(getInfiniteScrollMode(), filters.orderBy);

    const paginatedQuery = useImages({ ...filters, enabled: !isInfiniteScroll });
    const infiniteQuery = useInfiniteImages({ ...filters, enabled: isInfiniteScroll }, isRandom ? randomSeed : undefined);
    const randomImages = infiniteQuery.data?.pages.flatMap(pageData => pageData.items) ?? [];
    const images = isInfiniteScroll
        ? Array.from(new Map(randomImages.map(image => [image.id, image] as const)).values())
        : paginatedQuery.data?.items ?? [];
    const paginatedImages = paginatedQuery.data;
    const isLoading = isInfiniteScroll ? infiniteQuery.isLoading : paginatedQuery.isLoading;
    const error = isInfiniteScroll ? infiniteQuery.error : paginatedQuery.error;
    const refetch = isInfiniteScroll ? infiniteQuery.refetch : paginatedQuery.refetch;
    const handleRefresh = () => {
        if (isRandom && isInfiniteScroll) {
            const nextSeed = Math.floor(Math.random() * 0x7fffffff) + 1;
            setRandomSeed(nextSeed === randomSeed ? (nextSeed % 0x7fffffff) + 1 : nextSeed);
            return;
        }

        void refetch();
    };

    const { alternativeCount, isCheckingAlternatives } = useAlternativeSearch(
        isLoading,
        images,
        isNsfw,
        filters
    );

    useEffect(() => {
        if (isNsfw !== NsfwMode.False && !hasConsent() && !isBot()) setShowNsfwWarning(true);
    }, [isNsfw]);

    const handleEnableNsfw = () => {
        setSearchParams(prev => {
            prev.set('isNsfw', NsfwMode.All);
            return prev;
        });
    };

    const hasNsfwContent = isNsfw !== NsfwMode.False;

    return (
        <>
            <MetaTags
              title="Gallery"
              description="Browse thousands of categorized anime illustrations."
              isNsfw={hasNsfwContent}
            />
            <GalleryLayout
                images={images}
                isLoading={isLoading}
                error={error}
                refetch={refetch}
                onRefresh={handleRefresh}
                showRefreshButton={isRandom}
                infiniteScroll={isInfiniteScroll}
                onLoadMore={() => { void infiniteQuery.fetchNextPage(); }}
                hasMore={infiniteQuery.hasNextPage ?? false}
                isLoadingMore={infiniteQuery.isFetchingNextPage}
                isLoadMoreError={infiniteQuery.isFetchNextPageError}
                page={page}
                totalPages={paginatedImages?.totalPages || 1}
                setPage={setPage}
                searchParams={searchParams}
                setSearchParams={setSearchParams}
                emptyState={
                    <EmptyState
                        isCheckingAlternatives={isCheckingAlternatives}
                        alternativeCount={alternativeCount}
                        onEnableNsfw={handleEnableNsfw}
                        onClearFilters={() => { setSearchParams(new URLSearchParams()); refetch(); }}
                    />
                }
            />

            {showNsfwWarning && (
                <NsfwWarning
                    variant="modal"
                    onConsent={grantConsent}
                    onDecline={() => {
                        setSearchParams(prev => { prev.set('isNsfw', NsfwMode.False); return prev; });
                        setShowNsfwWarning(false);
                    }}
                />
            )}
        </>
    );
};

export default Gallery;