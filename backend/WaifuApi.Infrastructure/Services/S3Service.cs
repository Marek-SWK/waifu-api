using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;
using WaifuApi.Application.Interfaces;

namespace WaifuApi.Infrastructure.Services;

public class S3Service : IStorageService
{
    private readonly IAmazonS3 _s3Client;
    private readonly string _bucketName;

    public S3Service(IConfiguration configuration)
    {
        var accessKey = configuration["S3:AccessKey"];
        var secretKey = configuration["S3:SecretKey"];
        var serviceUrl = configuration["S3:ServiceUrl"];
        var region = configuration["S3:Region"];
        _bucketName = configuration["S3:BucketName"]!;
        
        if (string.IsNullOrEmpty(accessKey) || string.IsNullOrEmpty(secretKey) || string.IsNullOrEmpty(serviceUrl) || string.IsNullOrEmpty(_bucketName) || string.IsNullOrEmpty(region))
        {
            throw new InvalidOperationException("S3 configuration is incomplete. AccessKey, SecretKey, ServiceUrl, BucketName, and Region are required.");
        }

        var forcePathStyle = configuration.GetValue<bool>("S3:ForcePathStyle", false);
        var verifySsl = configuration.GetValue<bool>("S3:VerifySsl", true);

        var config = new AmazonS3Config
        {
            ServiceURL = serviceUrl,
            AuthenticationRegion = region,
            ForcePathStyle = forcePathStyle,
        };

        if (!verifySsl)
        {
            config.HttpClientFactory = new UntrustedCertClientFactory();
        }

        _s3Client = new AmazonS3Client(accessKey, secretKey, config);
    }

    public async Task UploadAsync(Stream stream, string fileName, string contentType)
    {
        var request = new PutObjectRequest
        {
            BucketName = _bucketName,
            Key = fileName,
            InputStream = stream,
            ContentType = contentType,
            AutoCloseStream = false,
            CannedACL = S3CannedACL.PublicRead
        };

        await _s3Client.PutObjectAsync(request);
    }

    public async Task<byte[]> DownloadAsync(string fileName, CancellationToken cancellationToken = default)
    {
        using var response = await _s3Client.GetObjectAsync(_bucketName, fileName, cancellationToken);
        await using var content = new MemoryStream();
        await response.ResponseStream.CopyToAsync(content, cancellationToken);
        return content.ToArray();
    }

    public async Task DeleteAsync(string fileName)
    {
        await _s3Client.DeleteObjectAsync(_bucketName, fileName);
    }

    public async Task<bool> ExistsAsync(string fileName)
    {
        try
        {
            await _s3Client.GetObjectMetadataAsync(_bucketName, fileName);
            return true;
        }
        catch (AmazonS3Exception ex) when (
            ex.StatusCode == HttpStatusCode.NotFound ||
            string.Equals(ex.ErrorCode, "NoSuchKey", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ex.ErrorCode, "NotFound", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
    }

    public async Task CopyAsync(
        string sourceFileName,
        string destinationFileName,
        bool isPublic)
    {
        var request = new CopyObjectRequest
        {
            SourceBucket = _bucketName,
            SourceKey = sourceFileName,
            DestinationBucket = _bucketName,
            DestinationKey = destinationFileName,
            CannedACL = isPublic ? S3CannedACL.PublicRead : S3CannedACL.Private
        };

        await _s3Client.CopyObjectAsync(request);
    }

    public async Task<List<string>> ListObjectsAsync(CancellationToken ct)
    {
        var keys = new List<string>();
        string? continuationToken = null;

        do
        {
            var request = new ListObjectsV2Request
            {
                BucketName = _bucketName,
                ContinuationToken = continuationToken
            };

            var response = await _s3Client.ListObjectsV2Async(request, ct);

            foreach (var obj in response.S3Objects)
            {
                keys.Add(obj.Key);
            }

            continuationToken = response.IsTruncated == true ? response.NextContinuationToken : null;
        } while (continuationToken != null);

        return keys;
    }

    private class UntrustedCertClientFactory : HttpClientFactory
    {
        public override HttpClient CreateHttpClient(IClientConfig clientConfig)
        {
            var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (message, cert, chain, errors) => true
            };
            return new HttpClient(handler);
        }
    }
}
