using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Pgvector.EntityFrameworkCore;
using WaifuApi.Application.Common.Exceptions;
using WaifuApi.Application.Common.Extensions;
using WaifuApi.Application.Common.Models;
using WaifuApi.Application.Common.Services;
using WaifuApi.Application.Common.Utilities;
using WaifuApi.Application.Interfaces;
using WaifuApi.Domain.Entities;
using WaifuApi.Domain.Enums;

namespace WaifuApi.Application.Features.Images.UploadImage;

public record UploadImageCommand(
    long UserId,
    Stream FileStream,
    string FileName,
    string ContentType,
    List<long> ArtistIds,
    List<string> TagSlugs,
    string? Source,
    bool IsNsfw,
    Role? UploaderRole = null
) : ICommand<ImageDto>;

public class UploadImageCommandHandler : ICommandHandler<UploadImageCommand, ImageDto>
{
    private readonly IWaifuDbContext _context;
    private readonly IStorageService _storageService;
    private readonly IImageProcessingService _imageProcessingService;
    private readonly ILogger<UploadImageCommandHandler> _logger;
    private readonly IReviewPolicy _reviewPolicy;
    private readonly string _cdnBaseUrl;
    private const int HammingDistanceThreshold = 4;

    public UploadImageCommandHandler(
        IWaifuDbContext context,
        IStorageService storageService,
        IImageProcessingService imageProcessingService,
        IReviewPolicy reviewPolicy,
        IConfiguration configuration,
        ILogger<UploadImageCommandHandler> logger)
    {
        _context = context;
        _storageService = storageService;
        _imageProcessingService = imageProcessingService;
        _reviewPolicy = reviewPolicy;
        _logger = logger;
        _cdnBaseUrl = configuration["Cdn:BaseUrl"] ?? throw new InvalidOperationException("Cdn:BaseUrl is required.");
    }

    public async ValueTask<ImageDto> Handle(UploadImageCommand request, CancellationToken cancellationToken)
    {
        var processedImage = await _imageProcessingService.ProcessAsync(request.FileStream, request.FileName);
        var metadata = processedImage.Metadata;

        var targetHash = BitArrayHelper.FromHex(metadata.PerceptualHash);

        var duplicate = await _context.Images
            .Where(i => i.PerceptualHash.HammingDistance(targetHash) <= HammingDistanceThreshold)
            .Select(i => new { i.Id })
            .FirstOrDefaultAsync(cancellationToken);

        if (duplicate != null)
        {
            throw new ConflictException($"Duplicate image found. ID: {duplicate.Id}");
        }

        var artists = new List<Artist>();
        if (request.ArtistIds.Any())
        {
            var foundArtists = await _context.Artists
                .Where(a => request.ArtistIds.Contains(a.Id))
                .ToListAsync(cancellationToken);

            if (foundArtists.Count != request.ArtistIds.Count)
            {
                var foundIds = foundArtists.Select(a => a.Id).ToList();
                var missingIds = request.ArtistIds.Except(foundIds).ToList();
                throw new KeyNotFoundException($"Artists with IDs {string.Join(", ", missingIds)} not found.");
            }
            artists = foundArtists;
        }

        var tags = new List<Tag>();
        if (request.TagSlugs.Any())
        {
            var trimmedSlugs = request.TagSlugs.Select(s => s.Trim()).ToList();
            var foundTags = await _context.Tags
                .Where(t => trimmedSlugs.Contains(t.Slug))
                .ToListAsync(cancellationToken);

            if (foundTags.Count != trimmedSlugs.Count)
            {
                var foundSlugs = foundTags.Select(t => t.Slug).ToList();
                var missingSlugs = trimmedSlugs.Except(foundSlugs).ToList();
                throw new KeyNotFoundException($"Tags with slugs {string.Join(", ", missingSlugs)} not found.");
            }
            tags = foundTags;
        }

        var requireImageReview = _reviewPolicy.RequiresReviewForNewContent(ReviewableContentType.Image, request.UploaderRole);

        var image = new Image
        {
            PerceptualHash = targetHash,
            Extension = metadata.Extension,
            DominantColor = metadata.DominantColor,
            Source = request.Source.ToNullIfEmpty()?.Trim(),
            Artists = artists,
            UploaderId = request.UserId,
            UploadedAt = DateTime.UtcNow,
            IsNsfw = request.IsNsfw,
            IsAnimated = metadata.IsAnimated,
            Width = metadata.Width,
            Height = metadata.Height,
            ByteSize = metadata.ByteSize,
            ReviewStatus = requireImageReview ? ReviewStatus.Pending : ReviewStatus.Accepted,
            Tags = tags
        };

        // Keep the database transaction open until all S3 objects have been uploaded.
        // S3 uploads are compensated if an upload fails; PostgreSQL and S3 cannot share
        // a truly atomic transaction.
        await using var transaction = await _context.BeginTransactionAsync(cancellationToken);

        _context.Images.Add(image);
        await _context.SaveChangesAsync(cancellationToken); // assigns image.Id

        _context.ReviewTasks.Add(
            ReviewTaskFactory.NewContent(ReviewableContentType.Image, image.Id, request.UserId, requireImageReview));
        await _context.SaveChangesAsync(cancellationToken);

        var attemptedKeys = new List<string>();

        try
        {
            // Upload the original file unchanged.
            request.FileStream.Position = 0;
            var originalKey = $"{image.Id}{metadata.Extension}";
            attemptedKeys.Add(originalKey);

            await _storageService.UploadAsync(
                request.FileStream,
                originalKey,
                request.ContentType);

            // Upload generated WebP thumbnails. Animated images have no thumbnails.
            foreach (var thumbnail in processedImage.Thumbnails)
            {
                var thumbnailKey =
                    $"thumbs/{thumbnail.Width}/{image.Id}{metadata.Extension}.webp";

                // Add before the request: a network error can leave the upload outcome uncertain.
                attemptedKeys.Add(thumbnailKey);

                await using var thumbnailStream =
                    new MemoryStream(thumbnail.Data, writable: false);

                await _storageService.UploadAsync(
                    thumbnailStream,
                    thumbnailKey,
                    "image/webp");
            }
        }
        catch (Exception uploadException)
        {
            var compensationErrors = new List<Exception>();

            // Delete every object whose upload was attempted, including one with an uncertain result.
            foreach (var key in attemptedKeys)
            {
                try
                {
                    await _storageService.DeleteAsync(key);
                }
                catch (Exception cleanupException)
                {
                    var wrappedException = new InvalidOperationException(
                        $"Could not clean up S3 object '{key}' after upload failure.",
                        cleanupException);

                    compensationErrors.Add(wrappedException);
                    _logger.LogError(
                        cleanupException,
                        "Could not clean up S3 object {ObjectKey} after image upload failure.",
                        key);
                }
            }

            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception rollbackException)
            {
                compensationErrors.Add(
                    new InvalidOperationException(
                        "Could not roll back the database transaction after image upload failure.",
                        rollbackException));

                _logger.LogCritical(
                    rollbackException,
                    "Database rollback failed for image {ImageId}.",
                    image.Id);
            }

            if (compensationErrors.Count > 0)
            {
                var allExceptions = new List<Exception> { uploadException };
                allExceptions.AddRange(compensationErrors);

                _logger.LogCritical(
                    uploadException,
                    "Image upload failed and compensation was incomplete for image {ImageId}. " +
                    "S3 objects may require manual cleanup.",
                    image.Id);

                throw new AggregateException(
                    $"Image {image.Id} upload failed and compensation was incomplete.",
                    allExceptions);
            }

            throw;
        }

        await transaction.CommitAsync(cancellationToken);

        var dto = image.ToDto(_cdnBaseUrl, includeUploaderId: true);
        dto.Favorites = 0;
        dto.LikedAt = null;
        return dto;
    }
}