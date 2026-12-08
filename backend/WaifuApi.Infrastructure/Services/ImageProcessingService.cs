using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CoenM.ImageHash.HashAlgorithms;
using Microsoft.Extensions.Configuration;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using WaifuApi.Application.Interfaces;

namespace WaifuApi.Infrastructure.Services;

public class ImageProcessingService : IImageProcessingService
{
    private readonly IConfiguration _configuration;
    private readonly PerceptualHash _perceptualHash;

    public ImageProcessingService(IConfiguration configuration)
    {
        _configuration = configuration;
        _perceptualHash = new PerceptualHash(); 
    }

    public async Task<ProcessedImage> ProcessAsync(Stream stream, string fileName)
    {
        stream.Position = 0;
        using var image = await Image.LoadAsync<Rgba32>(
            new DecoderOptions
            {
                ColorProfileHandling = ColorProfileHandling.Convert
            },
            stream);
        
        var width = image.Width;
        var height = image.Height;

        var extension = Path.GetExtension(fileName).ToLower();
        var isAnimated = image.Frames.Count > 1;

        // Resolution Check — animated images (GIFs etc.) use separate limits, falling back to static ones
        var minWidth = int.Parse(
            (isAnimated ? _configuration["Image:AnimatedMinWidth"] : null)
            ?? _configuration["Image:MinWidth"]
            ?? throw new InvalidOperationException("Image:MinWidth is required."));
        var minHeight = int.Parse(
            (isAnimated ? _configuration["Image:AnimatedMinHeight"] : null)
            ?? _configuration["Image:MinHeight"]
            ?? throw new InvalidOperationException("Image:MinHeight is required."));
        var maxWidth = int.Parse(
            (isAnimated ? _configuration["Image:AnimatedMaxWidth"] : null)
            ?? _configuration["Image:MaxWidth"]
            ?? throw new InvalidOperationException("Image:MaxWidth is required."));
        var maxHeight = int.Parse(
            (isAnimated ? _configuration["Image:AnimatedMaxHeight"] : null)
            ?? _configuration["Image:MaxHeight"]
            ?? throw new InvalidOperationException("Image:MaxHeight is required."));

        if (width < minWidth || height < minHeight)
        {
            throw new InvalidOperationException(
                $"Image resolution is too low ({width}x{height}). Minimum is {minWidth}x{minHeight}{(isAnimated ? " for animated images" : "")}.");
        }

        if (width > maxWidth || height > maxHeight)
        {
            throw new InvalidOperationException(
                $"Image resolution is too high ({width}x{height}). Maximum is {maxWidth}x{maxHeight}{(isAnimated ? " for animated images" : "")}.");
        }
        var byteSize = stream.Length;

        // Dominant Color
        var dominantColor = GetDominantColor(image);

        // Perceptual Hash using CoenM.ImageHash
        using var hashImage = image.Clone();
        var hash = _perceptualHash.Hash(hashImage);

        var metadata = new ImageMetadata(
            hash.ToString("X16"),
            dominantColor,
            width,
            height,
            byteSize,
            extension,
            isAnimated
        );

        var thumbnails = new List<ImageThumbnail>();

        // Animated images must retain their original animation.
        // Do not generate static thumbnails from their first frame.
        if (!isAnimated)
        {
            foreach (var targetWidth in new[] { 640 })
            {
                // Preserve aspect ratio and never upscale smaller images.
                // Match the previously generated ImageMagick WebPs: normalize orientation,
                // resize with a sharp downsampling filter, and omit source metadata.
                using var thumbnail = image.Clone(ctx => ctx.AutoOrient());
                var scale = Math.Min(1d, targetWidth / (double)thumbnail.Width);
                var thumbnailWidth = Math.Max(1, (int)Math.Round(thumbnail.Width * scale));
                var thumbnailHeight = Math.Max(1, (int)Math.Round(thumbnail.Height * scale));

                thumbnail.Mutate(ctx => ctx.Resize(new ResizeOptions
                {
                    Size = new Size(thumbnailWidth, thumbnailHeight),
                    Mode = ResizeMode.Stretch,
                    Sampler = KnownResamplers.Lanczos3,
                    Compand = true
                }));

                await using var output = new MemoryStream();
                await thumbnail.SaveAsWebpAsync(output, new WebpEncoder
                {
                    Quality = 80,
                    Method = WebpEncodingMethod.Level3,
                    SkipMetadata = true
                });

                thumbnails.Add(new ImageThumbnail(targetWidth, output.ToArray()));
            }
        }

        return new ProcessedImage(metadata, thumbnails);
    }

    private string GetDominantColor(Image<Rgba32> image)
    {
        using var clone = image.Clone(ctx => ctx.Resize(1, 1));
        var pixel = clone[0, 0];
        return $"#{pixel.R:X2}{pixel.G:X2}{pixel.B:X2}";
    }
}
