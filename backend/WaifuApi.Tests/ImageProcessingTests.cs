using System.Text;
using Microsoft.Extensions.Configuration;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using WaifuApi.Infrastructure.Services;
using Xunit;

namespace WaifuApi.Tests;

public class ImageProcessingTests
{
    private static ImageProcessingService CreateService(
        Dictionary<string, string?>? overrides = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Image:MinWidth"] = "1",
            ["Image:MinHeight"] = "1",
            ["Image:MaxWidth"] = "4096",
            ["Image:MaxHeight"] = "4096",

            ["Image:AnimatedMinWidth"] = "1",
            ["Image:AnimatedMinHeight"] = "1",
            ["Image:AnimatedMaxWidth"] = "4096",
            ["Image:AnimatedMaxHeight"] = "4096"
        };

        if (overrides is not null)
        {
            foreach (var setting in overrides)
                settings[setting.Key] = setting.Value;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        return new ImageProcessingService(configuration);
    }

    [Theory]
    [InlineData(".png")]
    [InlineData(".jpg")]
    public async Task ProcessAsync_StaticImage_GeneratesCorrectWebpThumbnails(
        string extension)
    {
        using var sourceImage = new Image<Rgba32>(1600, 900);
        using var sourceStream = new MemoryStream();

        if (extension == ".png")
            await sourceImage.SaveAsPngAsync(sourceStream);
        else
            await sourceImage.SaveAsJpegAsync(sourceStream);

        var originalBytes = sourceStream.ToArray();
        var originalSnapshot = originalBytes.ToArray();

        using var inputStream = new MemoryStream(
            originalBytes,
            writable: false);

        var result = await CreateService().ProcessAsync(
            inputStream,
            $"original{extension}");

        Assert.Equal(1600, result.Metadata.Width);
        Assert.Equal(900, result.Metadata.Height);
        Assert.Equal(extension, result.Metadata.Extension);
        Assert.Equal(originalBytes.Length, result.Metadata.ByteSize);
        Assert.False(result.Metadata.IsAnimated);

        Assert.Equal(2, result.Thumbnails.Count);
        Assert.Equal(640, result.Thumbnails[0].Width);
        Assert.Equal(1280, result.Thumbnails[1].Width);

        await AssertThumbnailAsync(
            result.Thumbnails[0].Data,
            640,
            360);

        await AssertThumbnailAsync(
            result.Thumbnails[1].Data,
            1280,
            720);

        Assert.Equal(originalSnapshot, inputStream.ToArray());
    }

    [Fact]
    public async Task ProcessAsync_SmallImage_DoesNotUpscaleThumbnails()
    {
        using var sourceImage = new Image<Rgba32>(320, 180);
        using var sourceStream = new MemoryStream();

        await sourceImage.SaveAsPngAsync(sourceStream);

        var originalBytes = sourceStream.ToArray();

        using var inputStream = new MemoryStream(
            originalBytes,
            writable: false);

        var result = await CreateService().ProcessAsync(
            inputStream,
            "small.png");

        Assert.False(result.Metadata.IsAnimated);
        Assert.Equal(2, result.Thumbnails.Count);

        await AssertThumbnailAsync(
            result.Thumbnails[0].Data,
            320,
            180);

        await AssertThumbnailAsync(
            result.Thumbnails[1].Data,
            320,
            180);
    }

    [Fact]
    public async Task ProcessAsync_AnimatedGif_DoesNotGenerateThumbnails()
    {
        using var gif = new Image<Rgba32>(800, 600);

        gif.Frames.AddFrame(gif.Frames.RootFrame);
        gif.Frames[1][0, 0] = new Rgba32(255, 0, 0, 255);

        using var gifStream = new MemoryStream();
        await gif.SaveAsGifAsync(gifStream);

        var originalBytes = gifStream.ToArray();
        var originalSnapshot = originalBytes.ToArray();

        // Verify that the test fixture really contains two frames.
        using (var verificationStream = new MemoryStream(originalBytes))
        using (var decodedGif = await Image.LoadAsync<Rgba32>(verificationStream))
        {
            Assert.Equal(2, decodedGif.Frames.Count);
        }

        using var inputStream = new MemoryStream(
            originalBytes,
            writable: false);

        var result = await CreateService().ProcessAsync(
            inputStream,
            "animated.gif");

        Assert.Equal(".gif", result.Metadata.Extension);
        Assert.Equal(800, result.Metadata.Width);
        Assert.Equal(600, result.Metadata.Height);
        Assert.Equal(originalBytes.Length, result.Metadata.ByteSize);
        Assert.True(result.Metadata.IsAnimated);

        Assert.Empty(result.Thumbnails);

        Assert.Equal(originalSnapshot, inputStream.ToArray());
    }


    [Fact]
    public async Task ProcessAsync_StaticImage_RejectsBelowMinimumResolution()
    {
        using var image = new Image<Rgba32>(99, 100);
        using var stream = new MemoryStream();

        await image.SaveAsPngAsync(stream);

        var service = CreateService(new Dictionary<string, string?>
        {
            ["Image:MinWidth"] = "100",
            ["Image:MinHeight"] = "100"
        });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ProcessAsync(stream, "small.png"));
    }

    [Fact]
    public async Task ProcessAsync_StaticImage_RejectsAboveMaximumResolution()
    {
        using var image = new Image<Rgba32>(101, 100);
        using var stream = new MemoryStream();

        await image.SaveAsPngAsync(stream);

        var service = CreateService(new Dictionary<string, string?>
        {
            ["Image:MaxWidth"] = "100",
            ["Image:MaxHeight"] = "4096"
        });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ProcessAsync(stream, "large.png"));
    }

    [Fact]
    public async Task ProcessAsync_AnimatedGif_RejectsBelowAnimatedMinimumResolution()
    {
        var gifBytes = await CreateAnimatedGifAsync(99, 100);

        using var stream = new MemoryStream(gifBytes);

        var service = CreateService(new Dictionary<string, string?>
        {
            ["Image:AnimatedMinWidth"] = "100",
            ["Image:AnimatedMinHeight"] = "100"
        });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ProcessAsync(stream, "small.gif"));
    }

    [Fact]
    public async Task ProcessAsync_AnimatedGif_RejectsAboveAnimatedMaximumResolution()
    {
        var gifBytes = await CreateAnimatedGifAsync(101, 100);

        using var stream = new MemoryStream(gifBytes);

        var service = CreateService(new Dictionary<string, string?>
        {
            ["Image:AnimatedMaxWidth"] = "100",
            ["Image:AnimatedMaxHeight"] = "4096"
        });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ProcessAsync(stream, "large.gif"));
    }

    private static async Task<byte[]> CreateAnimatedGifAsync(int width, int height)
    {
        using var gif = new Image<Rgba32>(width, height);

        gif.Frames.AddFrame(gif.Frames.RootFrame);
        gif.Frames[1][0, 0] = new Rgba32(255, 0, 0, 255);

        await using var stream = new MemoryStream();
        await gif.SaveAsGifAsync(stream);

        return stream.ToArray();
    }

    private static async Task AssertThumbnailAsync(
        byte[] data,
        int expectedWidth,
        int expectedHeight)
    {
        Assert.True(data.Length > 12);

        // WebP files use the RIFF container with WEBP as the format identifier.
        Assert.Equal("RIFF", Encoding.ASCII.GetString(data, 0, 4));
        Assert.Equal("WEBP", Encoding.ASCII.GetString(data, 8, 4));

        using var stream = new MemoryStream(data);
        using var decoded = await Image.LoadAsync<Rgba32>(stream);

        Assert.Equal(expectedWidth, decoded.Width);
        Assert.Equal(expectedHeight, decoded.Height);
    }

    [Fact]
    public async Task ProcessAsync_InvalidImageData_ThrowsUnknownImageFormatException()
    {
        using var stream = new MemoryStream(
            Encoding.UTF8.GetBytes("this is not a valid image"));

        var service = CreateService();

        await Assert.ThrowsAsync<UnknownImageFormatException>(
            () => service.ProcessAsync(stream, "invalid.png"));
    }

    [Fact]
    public async Task ProcessAsync_MissingRequiredConfiguration_ThrowsInvalidOperationException()
    {
        using var image = new Image<Rgba32>(100, 100);
        using var stream = new MemoryStream();

        await image.SaveAsPngAsync(stream);

        var service = CreateService(new Dictionary<string, string?>
        {
            ["Image:MinWidth"] = null
        });

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ProcessAsync(stream, "test.png"));

        Assert.Equal("Image:MinWidth is required.", exception.Message);
    }

}
