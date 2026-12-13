using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WaifuApi.Application.Interfaces;

namespace WaifuApi.Tests.Infrastructure;

public sealed record FakeStoredObject(byte[] Data, string ContentType, bool IsPublic);

public sealed record StorageOperation(
    string Name,
    string Key,
    string? SourceKey = null,
    string? ContentType = null,
    bool? IsPublic = null);

/// <summary>
/// Stateful in-memory S3 fake. Supports operation inspection and targeted failure injection.
/// </summary>
public class FakeStorageService : IStorageService
{
    private readonly Dictionary<string, FakeStoredObject> _objects =
        new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, FakeStoredObject> Objects => _objects;

    public List<StorageOperation> Operations { get; } = new();

    /// <summary>Operation name to fail: Upload, Download, Delete, Exists or Copy.</summary>
    public string? FailOperation { get; set; }

    /// <summary>Optional key to match. For Copy this is the destination key.</summary>
    public string? FailKey { get; set; }

    /// <summary>Optional absolute operation number to fail (1-based).</summary>
    public int? FailOnOperationNumber { get; set; }

    /// <summary>
    /// If true, the fake applies the operation and then throws.
    /// This simulates an uncertain network result.
    /// </summary>
    public bool FailAfterMutation { get; set; }

    public void SeedObject(
        string key,
        byte[]? data = null,
        string contentType = "application/octet-stream",
        bool isPublic = true)
    {
        _objects[key] = new FakeStoredObject(
            data?.ToArray() ?? Array.Empty<byte>(),
            contentType,
            isPublic);
    }

    public async Task UploadAsync(Stream stream, string fileName, string contentType)
    {
        var failure = Record("Upload", fileName, contentType: contentType, isPublic: true);
        ThrowBeforeMutation(failure);

        using var output = new MemoryStream();
        await stream.CopyToAsync(output);

        _objects[fileName] = new FakeStoredObject(
            output.ToArray(),
            contentType,
            IsPublic: true);

        ThrowAfterMutation(failure);
    }

    public Task DeleteAsync(string fileName)
    {
        var failure = Record("Delete", fileName);
        ThrowBeforeMutation(failure);

        _objects.Remove(fileName);

        ThrowAfterMutation(failure);
        return Task.CompletedTask;
    }

    public Task<byte[]> DownloadAsync(string fileName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var failure = Record("Download", fileName);
        ThrowBeforeMutation(failure);

        if (!_objects.TryGetValue(fileName, out var source))
            throw new FileNotFoundException($"Fake S3 object '{fileName}' does not exist.");

        ThrowAfterMutation(failure);
        return Task.FromResult(source.Data.ToArray());
    }

    public Task<bool> ExistsAsync(string fileName)
    {
        var failure = Record("Exists", fileName);
        ThrowBeforeMutation(failure);

        var exists = _objects.ContainsKey(fileName);

        ThrowAfterMutation(failure);
        return Task.FromResult(exists);
    }

    public Task CopyAsync(
        string sourceFileName,
        string destinationFileName,
        bool isPublic)
    {
        var failure = Record(
            "Copy",
            destinationFileName,
            sourceKey: sourceFileName,
            isPublic: isPublic);

        ThrowBeforeMutation(failure);

        if (!_objects.TryGetValue(sourceFileName, out var source))
            throw new FileNotFoundException(
                $"Fake S3 source object '{sourceFileName}' does not exist.");

        _objects[destinationFileName] = new FakeStoredObject(
            source.Data.ToArray(),
            source.ContentType,
            isPublic);

        ThrowAfterMutation(failure);
        return Task.CompletedTask;
    }

    public Task<List<string>> ListObjectsAsync(CancellationToken ct)
        => Task.FromResult(_objects.Keys.ToList());

    private Exception? Record(
        string operation,
        string key,
        string? sourceKey = null,
        string? contentType = null,
        bool? isPublic = null)
    {
        Operations.Add(new StorageOperation(
            operation,
            key,
            sourceKey,
            contentType,
            isPublic));

        var operationMatches = string.Equals(
            FailOperation,
            operation,
            StringComparison.Ordinal);

        var keyMatches = FailKey == null ||
            string.Equals(FailKey, key, StringComparison.Ordinal);

        var operationNumberMatches =
            FailOnOperationNumber == null ||
            Operations.Count == FailOnOperationNumber.Value;

        return operationMatches && keyMatches && operationNumberMatches
            ? new IOException($"Simulated S3 {operation} failure for '{key}'.")
            : null;
    }

    private void ThrowBeforeMutation(Exception? failure)
    {
        if (failure != null && !FailAfterMutation)
            throw failure;
    }

    private void ThrowAfterMutation(Exception? failure)
    {
        if (failure != null && FailAfterMutation)
            throw failure;
    }
}

/// <summary>Configurable image-processing fake for image-handler tests.</summary>
public class FakeImageProcessingService : IImageProcessingService
{
    public ProcessedImage? Result { get; set; }

    public List<string> ProcessedFileNames { get; } = new();

    public Task<ProcessedImage> ProcessAsync(Stream stream, string fileName)
    {
        ProcessedFileNames.Add(fileName);

        return Result != null
            ? Task.FromResult(Result)
            : throw new InvalidOperationException(
                "No ProcessedImage result was configured for the test.");
    }
}

/// <summary>Records CDN purge requests for assertions.</summary>
