using System.Collections;
using Microsoft.EntityFrameworkCore;
using WaifuApi.Application.Common.Models;
using WaifuApi.Application.Common.Utilities;
using WaifuApi.Application.Features.Images.UpdateImage;
using WaifuApi.Application.Interfaces;
using WaifuApi.Tests.Infrastructure;
using Xunit;

namespace WaifuApi.Tests;

public class UpdateImageTests
{
    [Fact]
    public async Task UpdateImage_ReplacesStaticImageWithAnimatedGif_RemovesOldThumbnails()
    {
        using var harness = new TestHarness();

        var imageId = await harness.SeedImageAsync();

        harness.Storage.SeedObject(
            $"{imageId}.png",
            new byte[] { 1, 2, 3 },
            "image/png");

        harness.Storage.SeedObject(
            $"thumbs/640/{imageId}.png.webp",
            new byte[] { 4, 5, 6 },
            "image/webp");

        harness.Storage.SeedObject(
            $"thumbs/1280/{imageId}.png.webp",
            new byte[] { 7, 8, 9 },
            "image/webp");

        var gifBytes = new byte[] { 10, 11, 12, 13 };

        harness.ImageProcessing.Result = new ProcessedImage(
            new ImageMetadata(
                BitArrayHelper.ToHex(new BitArray(64)),
                "#123456",
                800,
                600,
                gifBytes.Length,
                ".gif",
                true),
            Array.Empty<ImageThumbnail>());

        using var stream = new MemoryStream(gifBytes);

        await harness.SendAsync<ImageDto>(new UpdateImageCommand(
            imageId,
            null,
            false,
            null,
            null,
            null,
            null,
            stream,
            "replacement.gif",
            "image/gif"));

        var image = await harness.ReadAsync(
            db => db.Images.AsNoTracking().SingleAsync(i => i.Id == imageId));

        Assert.Equal(".gif", image.Extension);
        Assert.True(image.IsAnimated);
        Assert.Equal(800, image.Width);
        Assert.Equal(600, image.Height);

        Assert.Single(harness.Storage.Objects);

        Assert.Equal(
            gifBytes,
            harness.Storage.Objects[$"{imageId}.gif"].Data);

        Assert.Equal(
            "image/gif",
            harness.Storage.Objects[$"{imageId}.gif"].ContentType);

        Assert.DoesNotContain(
            harness.Storage.Objects.Keys,
            key => key.StartsWith("thumbs/", StringComparison.Ordinal));

        Assert.DoesNotContain(
            harness.Storage.Objects.Keys,
            key => key.StartsWith("_waifu-backups/", StringComparison.Ordinal));
    }


[Fact]
    public async Task UpdateImage_ChangesExtension_ReplacesOriginalAndThumbnails()
    {
        using var harness = new TestHarness();

        var imageId = await harness.SeedImageAsync();

        harness.Storage.SeedObject(
            $"{imageId}.png",
            new byte[] { 1, 2, 3 },
            "image/png");

        harness.Storage.SeedObject(
            $"thumbs/640/{imageId}.png.webp",
            new byte[] { 4, 5, 6 },
            "image/webp");

        harness.Storage.SeedObject(
            $"thumbs/1280/{imageId}.png.webp",
            new byte[] { 7, 8, 9 },
            "image/webp");

        var originalBytes = new byte[] { 10, 11, 12, 13 };
        var thumbnail640 = new byte[] { 20, 21, 22 };
        var thumbnail1280 = new byte[] { 30, 31, 32 };

        harness.ImageProcessing.Result = new ProcessedImage(
            new ImageMetadata(
                BitArrayHelper.ToHex(new BitArray(64)),
                "#123456",
                1920,
                1080,
                originalBytes.Length,
                ".jpg",
                false),
            new[]
            {
                new ImageThumbnail(640, thumbnail640),
                new ImageThumbnail(1280, thumbnail1280)
            });

        using var stream = new MemoryStream(originalBytes);

        await harness.SendAsync<ImageDto>(new UpdateImageCommand(
            imageId,
            null,
            false,
            null,
            null,
            null,
            null,
            stream,
            "replacement.jpg",
            "image/jpeg"));

        var image = await harness.ReadAsync(
            db => db.Images.AsNoTracking().SingleAsync(i => i.Id == imageId));

        Assert.Equal(".jpg", image.Extension);
        Assert.False(image.IsAnimated);
        Assert.Equal(1920, image.Width);
        Assert.Equal(1080, image.Height);

        Assert.Equal(3, harness.Storage.Objects.Count);

        Assert.Equal(
            originalBytes,
            harness.Storage.Objects[$"{imageId}.jpg"].Data);
        Assert.Equal(
            "image/jpeg",
            harness.Storage.Objects[$"{imageId}.jpg"].ContentType);

        Assert.Equal(
            thumbnail640,
            harness.Storage.Objects[$"thumbs/640/{imageId}.jpg.webp"].Data);
        Assert.Equal(
            "image/webp",
            harness.Storage.Objects[$"thumbs/640/{imageId}.jpg.webp"].ContentType);

        Assert.Equal(
            thumbnail1280,
            harness.Storage.Objects[$"thumbs/1280/{imageId}.jpg.webp"].Data);
        Assert.Equal(
            "image/webp",
            harness.Storage.Objects[$"thumbs/1280/{imageId}.jpg.webp"].ContentType);

        Assert.DoesNotContain(
            harness.Storage.Objects.Keys,
            key => key.StartsWith("_waifu-backups/", StringComparison.Ordinal));
    }

[Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateImage_WhenThumbnailUploadFails_RestoresOriginalObjects(
        bool failAfterMutation)
    {
        using var harness = new TestHarness();

        var imageId = await harness.SeedImageAsync();

        var originalBytes = new byte[] { 1, 2, 3 };
        var original640 = new byte[] { 4, 5, 6 };
        var original1280 = new byte[] { 7, 8, 9 };

        harness.Storage.SeedObject(
            $"{imageId}.png", originalBytes, "image/png");

        harness.Storage.SeedObject(
            $"thumbs/640/{imageId}.png.webp",
            original640,
            "image/webp");

        harness.Storage.SeedObject(
            $"thumbs/1280/{imageId}.png.webp",
            original1280,
            "image/webp");

        var replacementBytes = new byte[] { 10, 11, 12, 13 };

        harness.ImageProcessing.Result = new ProcessedImage(
            new ImageMetadata(
                BitArrayHelper.ToHex(new BitArray(64)),
                "#123456",
                1920,
                1080,
                replacementBytes.Length,
                ".jpg",
                false),
            new[]
            {
                new ImageThumbnail(640, new byte[] { 20, 21, 22 }),
                new ImageThumbnail(1280, new byte[] { 30, 31, 32 })
            });

        harness.Storage.FailOperation = "Upload";
        harness.Storage.FailKey = $"thumbs/640/{imageId}.jpg.webp";
        harness.Storage.FailAfterMutation = failAfterMutation;

        using var stream = new MemoryStream(replacementBytes);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            harness.SendAsync<ImageDto>(new UpdateImageCommand(
                imageId,
                null,
                false,
                null,
                null,
                null,
                null,
                stream,
                "replacement.jpg",
                "image/jpeg")));

        var image = await harness.ReadAsync(
            db => db.Images.AsNoTracking().SingleAsync(i => i.Id == imageId));

        Assert.Equal(".png", image.Extension);

        Assert.Equal(3, harness.Storage.Objects.Count);

        Assert.Equal(
            originalBytes,
            harness.Storage.Objects[$"{imageId}.png"].Data);

        Assert.Equal(
            original640,
            harness.Storage.Objects[$"thumbs/640/{imageId}.png.webp"].Data);

        Assert.Equal(
            original1280,
            harness.Storage.Objects[$"thumbs/1280/{imageId}.png.webp"].Data);

        Assert.DoesNotContain(
            harness.Storage.Objects.Keys,
            key => key.EndsWith(".jpg", StringComparison.Ordinal)
                || key.Contains(".jpg.webp", StringComparison.Ordinal)
                || key.StartsWith("_waifu-backups/", StringComparison.Ordinal));
    }

[Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateImage_WhenDeletingOldObjectFails_RestoresOriginalObjects(
        bool failAfterMutation)
    {
        using var harness = new TestHarness();

        var imageId = await harness.SeedImageAsync();

        var originalBytes = new byte[] { 1, 2, 3 };
        var original640 = new byte[] { 4, 5, 6 };
        var original1280 = new byte[] { 7, 8, 9 };

        harness.Storage.SeedObject(
            $"{imageId}.png", originalBytes, "image/png");

        harness.Storage.SeedObject(
            $"thumbs/640/{imageId}.png.webp",
            original640,
            "image/webp");

        harness.Storage.SeedObject(
            $"thumbs/1280/{imageId}.png.webp",
            original1280,
            "image/webp");

        var replacementBytes = new byte[] { 10, 11, 12, 13 };

        harness.ImageProcessing.Result = new ProcessedImage(
            new ImageMetadata(
                BitArrayHelper.ToHex(new BitArray(64)),
                "#123456",
                1920,
                1080,
                replacementBytes.Length,
                ".jpg",
                false),
            new[]
            {
                new ImageThumbnail(640, new byte[] { 20, 21, 22 }),
                new ImageThumbnail(1280, new byte[] { 30, 31, 32 })
            });

        harness.Storage.FailOperation = "Delete";
        harness.Storage.FailKey = $"{imageId}.png";
        harness.Storage.FailAfterMutation = failAfterMutation;

        using var stream = new MemoryStream(replacementBytes);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            harness.SendAsync<ImageDto>(new UpdateImageCommand(
                imageId,
                null,
                false,
                null,
                null,
                null,
                null,
                stream,
                "replacement.jpg",
                "image/jpeg")));

        var image = await harness.ReadAsync(
            db => db.Images.AsNoTracking().SingleAsync(i => i.Id == imageId));

        Assert.Equal(".png", image.Extension);

        Assert.Equal(3, harness.Storage.Objects.Count);

        Assert.Equal(
            originalBytes,
            harness.Storage.Objects[$"{imageId}.png"].Data);

        Assert.Equal(
            original640,
            harness.Storage.Objects[$"thumbs/640/{imageId}.png.webp"].Data);

        Assert.Equal(
            original1280,
            harness.Storage.Objects[$"thumbs/1280/{imageId}.png.webp"].Data);

        Assert.DoesNotContain(
            harness.Storage.Objects.Keys,
            key => key.EndsWith(".jpg", StringComparison.Ordinal)
                || key.Contains(".jpg.webp", StringComparison.Ordinal)
                || key.StartsWith("_waifu-backups/", StringComparison.Ordinal));
    }
}
