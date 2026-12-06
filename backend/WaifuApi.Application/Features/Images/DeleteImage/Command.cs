using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WaifuApi.Application.Interfaces;
using WaifuApi.Domain.Enums;

namespace WaifuApi.Application.Features.Images.DeleteImage;

public record DeleteImageCommand(long ImageId, long RequesterId, bool IsAdminOrModerator) : ICommand;

public class DeleteImageCommandHandler : ICommandHandler<DeleteImageCommand>
{
    private readonly IWaifuDbContext _context;
    private readonly IStorageService _storageService;
    private readonly ILogger<DeleteImageCommandHandler> _logger;

    public DeleteImageCommandHandler(
        IWaifuDbContext context,
        IStorageService storageService,
        ILogger<DeleteImageCommandHandler> logger)
    {
        _context = context;
        _storageService = storageService;
        _logger = logger;
    }

    public async ValueTask<Unit> Handle(
        DeleteImageCommand request,
        CancellationToken cancellationToken)
    {
        var image = await _context.Images.FindAsync(
            new object[] { request.ImageId },
            cancellationToken);

        if (image == null)
            throw new KeyNotFoundException($"Image with ID {request.ImageId} not found.");

        if (image.UploaderId != request.RequesterId && !request.IsAdminOrModerator)
            throw new UnauthorizedAccessException("You are not authorized to delete this image.");

        var pendingReports = await _context.Reports
            .Where(r => r.ImageId == request.ImageId && r.Status == ReportStatus.Pending)
            .ToListAsync(cancellationToken);

        var objectKeys = GetImageObjectKeys(image.Id, image.Extension);

        await using var transaction = await _context.BeginTransactionAsync(cancellationToken);

        // Back up all existing objects before deleting anything.
        var backupKeys = await CreateBackupsAsync(objectKeys);

        try
        {
            foreach (var key in objectKeys)
                await _storageService.DeleteAsync(key);

            // Only modify the database after all S3 deletions succeeded.
            foreach (var report in pendingReports)
            {
                report.Status = ReportStatus.Resolved;
                report.ReviewerNote = "The reported image was deleted by a moderator.";
            }

            _context.Images.Remove(image);
            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception operationException)
        {
            var recoveryErrors = new List<Exception>();

            try
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
            catch (Exception rollbackException)
            {
                recoveryErrors.Add(new InvalidOperationException(
                    "Could not roll back the database transaction.",
                    rollbackException));
            }

            var restoreErrors = await RestoreObjectsAsync(backupKeys);
            recoveryErrors.AddRange(restoreErrors);

            if (recoveryErrors.Count > 0)
            {
                _logger.LogCritical(
                    operationException,
                    "Image deletion failed and recovery was incomplete for image {ImageId}. " +
                    "Backup objects were retained: {BackupKeys}",
                    image.Id,
                    string.Join(", ", backupKeys.Values));

                foreach (var error in recoveryErrors)
                    _logger.LogError(error, "Recovery failed for image {ImageId}.", image.Id);

                var allExceptions = new List<Exception> { operationException };
                allExceptions.AddRange(recoveryErrors);

                throw new AggregateException(
                    $"Image {image.Id} deletion failed and recovery was incomplete. " +
                    "Backup objects were retained for manual recovery.",
                    allExceptions);
            }

            await DeleteBackupObjectsAsync(backupKeys.Values);
            throw;
        }

        // The database deletion has committed; backups are no longer needed.
        await DeleteBackupObjectsAsync(backupKeys.Values);

        return Unit.Value;
    }

    private static string[] GetImageObjectKeys(long imageId, string extension)
    {
        return new[]
        {
            $"{imageId}{extension}",
            $"thumbs/{imageId}{extension}.webp",
            $"thumbs/640/{imageId}{extension}.webp",
            $"thumbs/1280/{imageId}{extension}.webp"
        };
    }

    private async Task<Dictionary<string, string>> CreateBackupsAsync(
        IEnumerable<string> keys)
    {
        var backups = new Dictionary<string, string>(StringComparer.Ordinal);
        var backupPrefix = $"_waifu-backups/image-deletion/{Guid.NewGuid():N}";

        try
        {
            foreach (var key in keys)
            {
                if (!await _storageService.ExistsAsync(key))
                    continue;

                var backupKey = $"{backupPrefix}/{key}";

		// Acknowledge before Copy so that a partial copy can be cleaned up afterwards too
		backups.Add(key, backupKey);

                await _storageService.CopyAsync(
                    key,
                    backupKey,
                    isPublic: false);

            }

            return backups;
        }
        catch
        {
            await DeleteBackupObjectsAsync(backups.Values);
            throw;
        }
    }

    private async Task<List<Exception>> RestoreObjectsAsync(
        IReadOnlyDictionary<string, string> backups)
    {
        var errors = new List<Exception>();

        foreach (var (originalKey, backupKey) in backups)
        {
            try
            {
                await _storageService.CopyAsync(
                    backupKey,
                    originalKey,
                    isPublic: true);
            }
            catch (Exception ex)
            {
                errors.Add(new InvalidOperationException(
                    $"Could not restore S3 object '{originalKey}'.",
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
