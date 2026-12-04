using System;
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
using WaifuApi.Application.Common.Utilities;
using WaifuApi.Application.Interfaces;
using WaifuApi.Domain.Entities;
using WaifuApi.Domain.Enums;

namespace WaifuApi.Application.Features.Images.UpdateImage;

public record UpdateImageCommand(
    long Id,
    string? Source,
    bool IsNsfw,
    long? UserId,
    List<string>? TagSlugs, // Slugs
    List<long>? ArtistIds,
    ReviewStatus? ReviewStatus,
    // Optional file replacement
    Stream? FileStream = null,
    string? FileName = null,
    string? ContentType = null
) : ICommand<ImageDto>;

public class UpdateImageCommandHandler : ICommandHandler<UpdateImageCommand, ImageDto>
{
    private readonly IWaifuDbContext _context;
    private readonly IStorageService _storageService;
    private readonly IImageProcessingService _imageProcessingService;
    private readonly ILogger<UpdateImageCommandHandler> _logger;
    private readonly string _cdnBaseUrl;
    private const int HammingDistanceThreshold = 4;

    public UpdateImageCommandHandler(
        IWaifuDbContext context,
        IStorageService storageService,
        IImageProcessingService imageProcessingService,
        IConfiguration configuration,
        ILogger<UpdateImageCommandHandler> logger)
    {
        _context = context;
        _storageService = storageService;
        _imageProcessingService = imageProcessingService;
        _logger = logger;
        _cdnBaseUrl = configuration["Cdn:BaseUrl"] ?? throw new InvalidOperationException("Cdn:BaseUrl is required.");
    }

    public async ValueTask<ImageDto> Handle(UpdateImageCommand request, CancellationToken cancellationToken)
    {
        var image = await _context.Images
            .Include(i => i.Tags)
            .Include(i => i.Artists)
            .FirstOrDefaultAsync(i => i.Id == request.Id, cancellationToken);

        if (image == null)
        {
            throw new KeyNotFoundException($"Image with ID {request.Id} not found.");
        }

        await using var transaction = await _context.BeginTransactionAsync(cancellationToken);

        // Keep the previous extension for S3 cleanup and CDN invalidation.
        var oldExtension = image.Extension;
        var fileWasReplaced = false;
        ProcessedImage? processedImage = null;

        // Process new file if provided
        if (request.FileStream != null)
        {
            processedImage = await _imageProcessingService.ProcessAsync(request.FileStream, request.FileName!);
            var metadata = processedImage.Metadata;

            // Check for duplicates (excluding the current image)
            var targetHash = BitArrayHelper.FromHex(metadata.PerceptualHash);
            var duplicate = await _context.Images
                .Where(i => i.Id != request.Id && i.PerceptualHash.HammingDistance(targetHash) <= HammingDistanceThreshold)
                .Select(i => new { i.Id })
                .FirstOrDefaultAsync(cancellationToken);

            if (duplicate != null)
            {
                throw new ConflictException($"Duplicate image found. ID: {duplicate.Id}");
            }

            // Update image metadata from new file
            image.PerceptualHash = targetHash;
            image.Extension = metadata.Extension;
            image.DominantColor = metadata.DominantColor;
            image.IsAnimated = metadata.IsAnimated;
            image.Width = metadata.Width;
            image.Height = metadata.Height;
            image.ByteSize = metadata.ByteSize;
            fileWasReplaced = true;
        }

        image.Source = request.Source.ToNullIfEmpty()?.Trim();
        image.IsNsfw = request.IsNsfw;

        // Allow setting UserId to null if 0 or null is passed, or update it if a valid ID is passed
        if (request.UserId.HasValue)
        {
            if (request.UserId.Value == 0)
            {
                image.UploaderId = null;
            }
            else
            {
                var user = await _context.Users.FindAsync(new object[] { request.UserId.Value }, cancellationToken);
                if (user == null)
                {
                    throw new KeyNotFoundException($"User with ID {request.UserId.Value} not found.");
                }
                image.UploaderId = request.UserId.Value;
            }
        }
        else
        {
            image.UploaderId = null;
        }

        if (request.TagSlugs != null)
        {
            image.Tags.Clear();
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
                image.Tags = foundTags;
            }
        }

        if (request.ArtistIds != null)
        {
            image.Artists.Clear();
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
                image.Artists = foundArtists;
            }
        }

        if (request.ReviewStatus.HasValue)
        {
            image.ReviewStatus = request.ReviewStatus.Value;
        }

        // Keep the review queue in sync if a moderator accepts directly rather than via the queue.
        if (request.ReviewStatus == ReviewStatus.Accepted)
        {
            var openTask = await _context.ReviewTasks.FirstOrDefaultAsync(t =>
                t.Kind == ReviewTaskKind.NewContent &&
                t.TargetType == ReviewableContentType.Image &&
                t.TargetId == image.Id &&
                t.Status == ReviewTaskStatus.Pending, cancellationToken);
            if (openTask != null)
            {
                openTask.Status = ReviewTaskStatus.Approved;
                openTask.ResolvedAt = DateTime.UtcNow;
            }
        }

        if (fileWasReplaced && request.FileStream != null && processedImage != null)
        {
            var managedKeys = GetImageObjectKeys(image.Id, oldExtension)
                .Concat(GetImageObjectKeys(image.Id, image.Extension))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var desiredKeys = new HashSet<string>(StringComparer.Ordinal)
            {
                $"{image.Id}{image.Extension}"
            };

            foreach (var thumbnail in processedImage.Thumbnails)
            {
                desiredKeys.Add(GetThumbnailObjectKey(
                    image.Id,
                    image.Extension,
                    thumbnail.Width));
            }

            // Back up every existing object that may be overwritten or deleted.
            var backupKeys = await CreateBackupsAsync(managedKeys);

            try
            {
                // Upload the unchanged original file.
                request.FileStream.Position = 0;
                await _storageService.UploadAsync(
                    request.FileStream,
                    $"{image.Id}{image.Extension}",
                    request.ContentType!);

                // Upload generated WebP thumbnails.
                foreach (var thumbnail in processedImage.Thumbnails)
                {
                    var thumbnailKey = GetThumbnailObjectKey(
                        image.Id,
                        image.Extension,
                        thumbnail.Width);

                    await using var thumbnailStream =
                        new MemoryStream(thumbnail.Data, writable: false);

                    await _storageService.UploadAsync(
                        thumbnailStream,
                        thumbnailKey,
                        "image/webp");
                }

                // Remove obsolete objects only after all desired objects exist.
                foreach (var obsoleteKey in managedKeys.Where(key => !desiredKeys.Contains(key)))
                {
                    await _storageService.DeleteAsync(obsoleteKey);
                }

                // Persist metadata only after the S3 replacement succeeded.
                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (Exception operationException)
            {
                var restoreErrors = await RestoreObjectsAsync(managedKeys, backupKeys);

                if (restoreErrors.Count > 0)
                {
                    _logger.LogCritical(
                        operationException,
                        "S3 rollback failed for image {ImageId}. Backup objects were retained: {BackupKeys}",
                        image.Id,
                        string.Join(", ", backupKeys.Values));

                    foreach (var restoreError in restoreErrors)
                    {
                        _logger.LogError(
                            restoreError,
                            "Failed to restore an S3 object for image {ImageId}.",
                            image.Id);
                    }

                    var allExceptions = new List<Exception> { operationException };
                    allExceptions.AddRange(restoreErrors);

                    throw new AggregateException(
                        $"Image {image.Id} replacement failed and S3 restoration was incomplete. " +
                        "Backup objects were retained for manual recovery.",
                        allExceptions);
                }

                await DeleteBackupObjectsAsync(backupKeys.Values);
                throw;
            }

            // Successful replacement: remove temporary backups.
            await DeleteBackupObjectsAsync(backupKeys.Values);
        }
        else
        {
            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var dto = image.ToDto(_cdnBaseUrl, includeUploaderId: true);
        dto.Favorites = 0;
        dto.LikedAt = null;
        return dto;
    }

    private static IEnumerable<string> GetImageObjectKeys(long imageId, string extension)
    {
        yield return $"{imageId}{extension}";
        yield return GetThumbnailObjectKey(imageId, extension, 640);
        yield return GetThumbnailObjectKey(imageId, extension, 1280);
    }

    private static string GetThumbnailObjectKey(long imageId, string extension, int width)
        => $"thumbs/{width}/{imageId}{extension}.webp";

    private async Task<Dictionary<string, string>> CreateBackupsAsync(IEnumerable<string> keys)
    {
        var backups = new Dictionary<string, string>(StringComparer.Ordinal);
        var backupPrefix = $"_waifu-backups/image-replacement/{Guid.NewGuid():N}";

        try
        {
            foreach (var key in keys)
            {
                if (!await _storageService.ExistsAsync(key))
                    continue;

                var backupKey = $"{backupPrefix}/{key}";
                await _storageService.CopyAsync(key, backupKey, isPublic: false);
                backups.Add(key, backupKey);
            }

            return backups;
        }
        catch
        {
            // No source object has been modified yet. Remove partial backups.
            await DeleteBackupObjectsAsync(backups.Values);
            throw;
        }
    }

    private async Task<List<Exception>> RestoreObjectsAsync(
        IEnumerable<string> keys,
        IReadOnlyDictionary<string, string> backups)
    {
        var errors = new List<Exception>();

        foreach (var key in keys)
        {
            try
            {
                if (backups.TryGetValue(key, out var backupKey))
                {
                    await _storageService.CopyAsync(
                        backupKey,
                        key,
                        isPublic: true);
                }
                else
                {
                    // The object did not exist before the replacement.
                    await _storageService.DeleteAsync(key);
                }
            }
            catch (Exception ex)
            {
                errors.Add(new InvalidOperationException(
                    $"Could not restore S3 object '{key}'.",
                    ex));
            }
        }

        return errors;
    }

    private async Task DeleteBackupObjectsAsync(IEnumerable<string> backupKeys)
    {
        foreach (var backupKey in backupKeys)
        {
            try
            {
                await _storageService.DeleteAsync(backupKey);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Could not delete temporary S3 backup object {BackupKey}.",
                    backupKey);
            }
        }
    }

}