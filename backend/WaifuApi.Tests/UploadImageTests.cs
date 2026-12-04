using System.Collections;
using Microsoft.EntityFrameworkCore;
using WaifuApi.Application.Common.Models;
using WaifuApi.Application.Common.Utilities;
using WaifuApi.Application.Features.Images.UploadImage;
using WaifuApi.Application.Interfaces;
using WaifuApi.Domain.Enums;
using WaifuApi.Tests.Infrastructure;
using Xunit;

namespace WaifuApi.Tests;

public class UploadImageTests
{
    [Fact]
    public async Task UploadImage_StaticImage_UploadsOriginalAndBothWebpThumbnails()
    {
        using var harness = new TestHarness();

        var userId = await harness.SeedUserAsync();
        var originalBytes = new byte[] { 1, 2, 3, 4, 5 };
        var thumbnail640 = new byte[] { 10, 11, 12 };
        var thumbnail1280 = new byte[] { 20, 21, 22 };

        harness.ImageProcessing.Result = CreateProcessedImage(
            originalBytes.Length,
            isAnimated: false,
            new ImageThumbnail(640, thumbnail640),
            new ImageThumbnail(1280, thumbnail1280));

        using var stream = new MemoryStream(originalBytes);
        stream.Position = stream.Length;

        await harness.SendAsync<ImageDto>(new UploadImageCommand(
            userId,
            stream,
            "original.png",
            "image/png",
            new List<long>(),
            new List<string>(),
            null,
            false));

        var image = await harness.ReadAsync(
            db => db.Images.AsNoTracking().SingleAsync());

        var originalKey = $"{image.Id}.png";
        var thumbnail640Key = $"thumbs/640/{image.Id}.png.webp";
        var thumbnail1280Key = $"thumbs/1280/{image.Id}.png.webp";

        Assert.Equal(3, harness.Storage.Objects.Count);

        Assert.Equal(originalBytes, harness.Storage.Objects[originalKey].Data);
        Assert.Equal("image/png", harness.Storage.Objects[originalKey].ContentType);

        Assert.Equal(thumbnail640, harness.Storage.Objects[thumbnail640Key].Data);
        Assert.Equal("image/webp", harness.Storage.Objects[thumbnail640Key].ContentType);

        Assert.Equal(thumbnail1280, harness.Storage.Objects[thumbnail1280Key].Data);
        Assert.Equal("image/webp", harness.Storage.Objects[thumbnail1280Key].ContentType);

        Assert.All(
            harness.Storage.Objects.Values,
            storedObject => Assert.True(storedObject.IsPublic));
    }

    [Fact]
    public async Task UploadImage_AnimatedImage_UploadsOnlyOriginal()
    {
        using var harness = new TestHarness();

        var userId = await harness.SeedUserAsync();
        var originalBytes = new byte[] { 31, 32, 33 };

        harness.ImageProcessing.Result = CreateProcessedImage(
            originalBytes.Length,
            isAnimated: true);

        using var stream = new MemoryStream(originalBytes);

        await harness.SendAsync<ImageDto>(new UploadImageCommand(
            userId,
            stream,
            "animation.gif",
            "image/gif",
            new List<long>(),
            new List<string>(),
            null,
            false));

        var image = await harness.ReadAsync(
            db => db.Images.AsNoTracking().SingleAsync());

        Assert.True(image.IsAnimated);
        Assert.Single(harness.Storage.Objects);

        var storedObject = harness.Storage.Objects[$"{image.Id}.gif"];
        Assert.Equal(originalBytes, storedObject.Data);
        Assert.Equal("image/gif", storedObject.ContentType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UploadImage_WhenThumbnailUploadFails_CleansUpAttemptedObjects(
        bool failAfterMutation)
    {
        using var harness = new TestHarness();

        var userId = await harness.SeedUserAsync();
        var originalBytes = new byte[] { 41, 42, 43 };

        harness.ImageProcessing.Result = CreateProcessedImage(
            originalBytes.Length,
            isAnimated: false,
            new ImageThumbnail(640, new byte[] { 50, 51 }),
            new ImageThumbnail(1280, new byte[] { 60, 61 }));

        // Original upload is operation 1; the 640px thumbnail is operation 2.
        harness.Storage.FailOperation = "Upload";
        harness.Storage.FailOnOperationNumber = 2;
        harness.Storage.FailAfterMutation = failAfterMutation;

        using var stream = new MemoryStream(originalBytes);

        await Assert.ThrowsAsync<IOException>(() =>
            harness.SendAsync<ImageDto>(new UploadImageCommand(
                userId,
                stream,
                "original.png",
                "image/png",
                new List<long>(),
                new List<string>(),
                null,
                false)));

        Assert.Empty(harness.Storage.Objects);

        Assert.Equal(
            2,
            harness.Storage.Operations.Count(operation => operation.Name == "Upload"));

        Assert.Equal(
            2,
            harness.Storage.Operations.Count(operation => operation.Name == "Delete"));
    }

    private static ProcessedImage CreateProcessedImage(
        long byteSize,
        bool isAnimated,
        params ImageThumbnail[] thumbnails)
    {
        var metadata = new ImageMetadata(
            BitArrayHelper.ToHex(new BitArray(64)),
            "#123456",
            1920,
            1080,
            byteSize,
            isAnimated ? ".gif" : ".png",
            isAnimated);

        return new ProcessedImage(metadata, thumbnails);
    }
}
