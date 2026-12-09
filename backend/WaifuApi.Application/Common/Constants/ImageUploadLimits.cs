using Microsoft.Extensions.Configuration;

namespace WaifuApi.Application.Common.Constants;

public static class ImageUploadLimits
{
    public const int DefaultMaxUploadSizeMb = 10;

    public static int GetMaxUploadSizeMb(IConfiguration configuration)
    {
        return int.TryParse(configuration[ConfigurationKeys.Image.MaxUploadSizeMb], out var value) && value > 0
            ? value
            : DefaultMaxUploadSizeMb;
    }
}
