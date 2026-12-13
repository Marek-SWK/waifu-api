using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace WaifuApi.Application.Interfaces;

public interface IStorageService
{
    Task UploadAsync(Stream stream, string fileName, string contentType);
    Task<byte[]> DownloadAsync(string fileName, CancellationToken cancellationToken = default);
    Task DeleteAsync(string fileName);
    Task<bool> ExistsAsync(string fileName);
    Task CopyAsync(string sourceFileName, string destinationFileName, bool isPublic);
    Task<List<string>> ListObjectsAsync(CancellationToken ct);
}
