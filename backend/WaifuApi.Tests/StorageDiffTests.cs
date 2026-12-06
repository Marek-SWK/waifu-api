using System.Collections;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using WaifuApi.Application.Common.Constants;
using WaifuApi.Application.Features.Images.GetStorageDiff;
using WaifuApi.Application.Interfaces;
using WaifuApi.Domain.Entities;
using WaifuApi.Tests.Infrastructure;
using Xunit;

namespace WaifuApi.Tests;

public class StorageDiffTests
{
    [Fact]
    public async Task OrphansInS3_RecognizesMatchingWebpThumbnails()
    {
        await using var db = CreateDb();
        var imageId = await AddImageAsync(db);

        var orphanKeys = new List<string>
        {
            $"{imageId}.png",
            $"thumbs/{imageId}.png.webp",
            $"thumbs/640/{imageId}.png.webp",
            $"thumbs/1280/{imageId}.png.webp",

            // Thumbnails without a corresponding database image are genuine orphans.
            "thumbs/640/99999.png.webp",
            "thumbs/1280/99999.png.webp",
            "thumbs/99999.png.webp",

            // Unknown files and unsupported thumbnail paths remain visible.
            "legacy/unknown.bin",
            $"thumbs/320/{imageId}.png.webp",
            $"thumbs/640/nested/{imageId}.png.webp",
            "99999.png",

            // Healthcheck objects are excluded.
            "healthcheck/probe"
        };

        var handler = CreateHandler(db, orphanKeys);

        var result = await handler.Handle(
            new GetStorageDiffQuery
            {
                Mode = StorageDiffMode.OrphansInS3,
                Page = 1,
                PageSize = 100
            },
            CancellationToken.None);

        Assert.Equal(7, result.TotalCount);
        Assert.Equal(
            new[]
            {
                "thumbs/640/99999.png.webp",
                "thumbs/1280/99999.png.webp",
                "thumbs/99999.png.webp",
                "legacy/unknown.bin",
                $"thumbs/320/{imageId}.png.webp",
                $"thumbs/640/nested/{imageId}.png.webp",
                "99999.png"
            },
            result.Items.Select(x => x.FileName));
    }

    [Fact]
    public async Task MissingFromS3_StillChecksOnlyOriginalFiles()
    {
        await using var db = CreateDb();
        var imageId = await AddImageAsync(db);

        var storage = new TestStorageService(new List<string>
        {
            $"thumbs/{imageId}.png.webp",
            $"thumbs/640/{imageId}.png.webp",
            $"thumbs/1280/{imageId}.png.webp"
        });

        var handler = new GetStorageDiffQueryHandler(
            db,
            storage,
            CreateConfiguration());

        var result = await handler.Handle(
            new GetStorageDiffQuery
            {
                Mode = StorageDiffMode.MissingFromS3,
                Page = 1,
                PageSize = 100
            },
            CancellationToken.None);

        var missing = Assert.Single(result.Items);
        Assert.Equal($"{imageId}.png", missing.FileName);
        Assert.Equal(imageId, missing.Id);
    }

    [Fact]
    public async Task MissingThumbnails_ListsOnlyStaticImagesWithPresentOriginals()
    {
        await using var db = CreateDb();
        var missingThumbnailId = await AddImageAsync(db);
        var existingThumbnailId = await AddImageAsync(db);
        var animatedImageId = await AddImageAsync(db, isAnimated: true);
        _ = await AddImageAsync(db); // Original is also missing, so this is not a thumbnail-only discrepancy.

        var storage = new TestStorageService(new List<string>
        {
            $"{missingThumbnailId}.png",
            $"{existingThumbnailId}.png",
            $"thumbs/{existingThumbnailId}.png.webp",
            $"{animatedImageId}.gif"
        });

        var handler = new GetStorageDiffQueryHandler(
            db,
            storage,
            CreateConfiguration());

        var result = await handler.Handle(
            new GetStorageDiffQuery
            {
                Mode = StorageDiffMode.MissingThumbnails,
                Page = 1,
                PageSize = 100
            },
            CancellationToken.None);

        var missing = Assert.Single(result.Items);
        Assert.Equal(missingThumbnailId, missing.Id);
        Assert.Equal($"thumbs/{missingThumbnailId}.png.webp", missing.FileName);
    }

    private static TestDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<TestDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new TestDbContext(options);
    }

    private static async Task<long> AddImageAsync(TestDbContext db, bool isAnimated = false)
    {
        var image = new Image
        {
            PerceptualHash = new BitArray(64),
            Extension = isAnimated ? ".gif" : ".png",
            IsAnimated = isAnimated,
            DominantColor = "#000000",
            Width = 100,
            Height = 100,
            ByteSize = 1000
        };

        db.Images.Add(image);
        await db.SaveChangesAsync();

        return image.Id;
    }

    private static GetStorageDiffQueryHandler CreateHandler(
        TestDbContext db,
        List<string> s3Keys)
    {
        return new GetStorageDiffQueryHandler(
            db,
            new TestStorageService(s3Keys),
            CreateConfiguration());
    }

    private static IConfiguration CreateConfiguration()
    {
        var settings = new Dictionary<string, string?>
        {
            [ConfigurationKeys.Cdn.BaseUrl] = "https://cdn.test",
            [ConfigurationKeys.StorageDiff.DefaultPageSize] = "100",
            [ConfigurationKeys.StorageDiff.MaxPageSize] = "1000"
        };

        return new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
    }

    private sealed class TestStorageService(List<string> keys) : IStorageService
    {
        public Task UploadAsync(Stream stream, string fileName, string contentType)
            => Task.CompletedTask;

        public Task DeleteAsync(string fileName)
            => Task.CompletedTask;

        public Task<bool> ExistsAsync(string fileName)
            => Task.FromResult(keys.Contains(fileName));

        public Task CopyAsync(string sourceFileName, string destinationFileName, bool isPublic)
        {
            if (keys.Contains(sourceFileName))
            {
                keys.Remove(destinationFileName);
                keys.Add(destinationFileName);
            }

            return Task.CompletedTask;
        }

        public Task<List<string>> ListObjectsAsync(CancellationToken ct)
            => Task.FromResult(new List<string>(keys));
    }
}
