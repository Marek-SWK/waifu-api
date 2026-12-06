using Microsoft.EntityFrameworkCore;
using WaifuApi.Application.Features.Images.DeleteImage;
using WaifuApi.Tests.Infrastructure;
using Xunit;

namespace WaifuApi.Tests;

public class DeleteImageTests
{
    [Fact]
    public async Task DeleteImage_Success_DeletesOriginalThumbnailsAndDatabaseRecord()
    {
        using var harness = new TestHarness();

        var imageId = await harness.SeedImageAsync();
        var expectedObjects = SeedImageObjects(harness, imageId);

        await harness.SendAsync<global::Mediator.Unit>(
            new DeleteImageCommand(imageId, 0, true));

        var imageExists = await harness.ReadAsync(
            db => db.Images.AnyAsync(image => image.Id == imageId));

        Assert.False(imageExists);

        foreach (var key in expectedObjects.Keys)
            Assert.False(harness.Storage.Objects.ContainsKey(key), $"Object '{key}' still exists.");

        Assert.Empty(harness.Storage.Objects);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteImage_WhenStorageDeleteFails_RestoresObjectsAndKeepsDatabaseRecord(
        bool failAfterMutation)
    {
        using var harness = new TestHarness();

        var imageId = await harness.SeedImageAsync();
        var expectedObjects = SeedImageObjects(harness, imageId);

        var failingKey = $"thumbs/{imageId}.png.webp";
        harness.Storage.FailOperation = "Delete";
        harness.Storage.FailKey = failingKey;
        harness.Storage.FailAfterMutation = failAfterMutation;

        await Assert.ThrowsAsync<IOException>(() =>
            harness.SendAsync<global::Mediator.Unit>(
                new DeleteImageCommand(imageId, 0, true)));

        var imageExists = await harness.ReadAsync(
            db => db.Images.AnyAsync(image => image.Id == imageId));

        Assert.True(imageExists, "The database image record should still exist.");

        foreach (var (key, expected) in expectedObjects)
        {
            Assert.True(
                harness.Storage.Objects.TryGetValue(key, out var actual),
                $"Object '{key}' was not restored.");

            Assert.Equal(expected.Data, actual!.Data);
            Assert.Equal(expected.ContentType, actual.ContentType);
            Assert.True(actual.IsPublic);
        }

        Assert.DoesNotContain(
            harness.Storage.Objects.Keys,
            key => key.StartsWith("_waifu-backups/", StringComparison.Ordinal));
    }

    private static Dictionary<string, FakeStoredObject> SeedImageObjects(
        TestHarness harness,
        long imageId)
    {
        var objects = new Dictionary<string, FakeStoredObject>
        {
            [$"{imageId}.png"] = new(
                new byte[] { 1, 2, 3, 4 },
                "image/png",
                true),

            [$"thumbs/{imageId}.png.webp"] = new(
                new byte[] { 13, 14, 15, 16 },
                "image/webp",
                true),

            [$"thumbs/640/{imageId}.png.webp"] = new(
                new byte[] { 5, 6, 7, 8 },
                "image/webp",
                true),

            [$"thumbs/1280/{imageId}.png.webp"] = new(
                new byte[] { 9, 10, 11, 12 },
                "image/webp",
                true)
        };

        foreach (var (key, value) in objects)
        {
            harness.Storage.SeedObject(
                key,
                value.Data,
                value.ContentType,
                value.IsPublic);
        }

        return objects;
    }
}
