using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WaifuApi.Application.Interfaces;

namespace WaifuApi.Application.Features.Images.GenerateMissingThumbnails;

public record GenerateMissingThumbnailsCommand(
    IReadOnlyCollection<long> ImageIds,
    bool OverwriteExisting = false)
    : ICommand<GenerateMissingThumbnailsResponse>;

public record ThumbnailGenerationResult(
    long ImageId,
    bool Success,
    bool AlreadyExists,
    string? Error);

public record GenerateMissingThumbnailsResponse(
    IReadOnlyList<ThumbnailGenerationResult> Results);

public class GenerateMissingThumbnailsCommandHandler
    : ICommandHandler<GenerateMissingThumbnailsCommand, GenerateMissingThumbnailsResponse>
{
    private readonly IWaifuDbContext _context;
    private readonly IStorageService _storageService;
    private readonly IImageProcessingService _imageProcessingService;
    private readonly ILogger<GenerateMissingThumbnailsCommandHandler> _logger;

    public GenerateMissingThumbnailsCommandHandler(
        IWaifuDbContext context,
        IStorageService storageService,
        IImageProcessingService imageProcessingService,
        ILogger<GenerateMissingThumbnailsCommandHandler> logger)
    {
        _context = context;
        _storageService = storageService;
        _imageProcessingService = imageProcessingService;
        _logger = logger;
    }

    public async ValueTask<GenerateMissingThumbnailsResponse> Handle(
        GenerateMissingThumbnailsCommand request,
        CancellationToken cancellationToken)
    {
        var imageIds = request.ImageIds.Distinct().ToArray();
        var images = await _context.Images
            .AsNoTracking()
            .Where(image => imageIds.Contains(image.Id))
            .ToDictionaryAsync(image => image.Id, cancellationToken);

        var results = new List<ThumbnailGenerationResult>(imageIds.Length);

        foreach (var imageId in imageIds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!images.TryGetValue(imageId, out var image) || image.IsAnimated)
            {
                results.Add(new ThumbnailGenerationResult(
                    imageId,
                    Success: false,
                    AlreadyExists: false,
                    Error: "Image was not found or is animated."));
                continue;
            }

            var originalKey = $"{image.Id}{image.Extension}";
            var thumbnailKey = $"thumbs/{image.Id}{image.Extension}.webp";

            try
            {
                if (!request.OverwriteExisting && await _storageService.ExistsAsync(thumbnailKey))
                {
                    results.Add(new ThumbnailGenerationResult(
                        imageId,
                        Success: true,
                        AlreadyExists: true,
                        Error: null));
                    continue;
                }

                if (!await _storageService.ExistsAsync(originalKey))
                {
                    results.Add(new ThumbnailGenerationResult(
                        imageId,
                        Success: false,
                        AlreadyExists: false,
                        Error: "Original image is missing from S3."));
                    continue;
                }

                var originalData = await _storageService.DownloadAsync(originalKey, cancellationToken);
                await using var originalStream = new MemoryStream(originalData, writable: false);
                var processedImage = await _imageProcessingService.ProcessAsync(originalStream, originalKey);
                var thumbnail = processedImage.Thumbnails.FirstOrDefault(item => item.Width == 640);

                if (thumbnail == null)
                {
                    results.Add(new ThumbnailGenerationResult(
                        imageId,
                        Success: false,
                        AlreadyExists: false,
                        Error: "No 640px thumbnail could be generated."));
                    continue;
                }

                await using var thumbnailStream = new MemoryStream(thumbnail.Data, writable: false);
                await _storageService.UploadAsync(thumbnailStream, thumbnailKey, "image/webp");

                results.Add(new ThumbnailGenerationResult(
                    imageId,
                    Success: true,
                    AlreadyExists: false,
                    Error: null));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Failed to generate the 640px thumbnail for image {ImageId}.", imageId);
                results.Add(new ThumbnailGenerationResult(
                    imageId,
                    Success: false,
                    AlreadyExists: false,
                    Error: exception.Message));
            }
        }

        return new GenerateMissingThumbnailsResponse(results);
    }
}
