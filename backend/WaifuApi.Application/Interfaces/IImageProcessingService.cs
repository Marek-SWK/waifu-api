using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace WaifuApi.Application.Interfaces;

public record ImageMetadata(
    string PerceptualHash,
    string DominantColor,
    int Width,
    int Height,
    long ByteSize,
    string Extension,
    bool IsAnimated
);

public record ImageThumbnail(int Width, byte[] Data);

public record ProcessedImage(
    ImageMetadata Metadata,
    IReadOnlyList<ImageThumbnail> Thumbnails
);

public interface IImageProcessingService
{
    Task<ProcessedImage> ProcessAsync(Stream stream, string fileName);
}
