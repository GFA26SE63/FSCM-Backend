using System.Security.Cryptography;
using Path = System.IO.Path;
using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.DataProtection;

namespace FSCM.API.Workers;

// This is a transfer optimization only. The factory remains authoritative, even after a restart.
public sealed class ProductionSupplyCheckpoint(IDataProtectionProvider protection, IConfiguration configuration,
    ILogger<ProductionSupplyCheckpoint> logger) : IProductionSupplyCheckpoint
{
    private const string Purpose = "FSCM.ProductionSupply.v1";

    private string? Location(string scope)
    {
        var folder = configuration["BackgroundJobs:DeliverySupplyPolling:CheckpointDirectory"];
        if (string.IsNullOrWhiteSpace(folder))
        {
            var home = configuration["HOME"];
            if (string.IsNullOrWhiteSpace(home) || string.IsNullOrWhiteSpace(configuration["WEBSITE_SITE_NAME"])) return null;
            folder = Path.Combine(home, "data", "fscm-sync");
        }
        if (scope.Length != 64 || !scope.All(char.IsAsciiHexDigit) || !Path.IsPathFullyQualified(folder)) return null;
        return Path.Combine(folder, $"supply-{scope}.bin");
    }

    public async Task<ProductionDeliverySupply[]?> LoadAsync(string scope, CancellationToken ct)
    {
        try
        {
            var path = Location(scope);
            if (path == null || !File.Exists(path)) return null;
            var encrypted = await File.ReadAllBytesAsync(path, ct);
            var bytes = protection.CreateProtector(Purpose, scope).Unprotect(encrypted);
            return JsonSerializer.Deserialize<ProductionDeliverySupply[]>(bytes, JsonSerializerOptions.Web);
        }
        catch (Exception e) when (Unavailable(e))
        {
            logger.LogWarning("Ignoring unreadable production supply checkpoint ({ErrorType}).", e.GetType().Name);
            return null;
        }
    }

    public async Task SaveAsync(string scope, ProductionDeliverySupply[] rows, CancellationToken ct)
    {
        try
        {
            var path = Location(scope);
            if (path == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(rows, JsonSerializerOptions.Web);
            var encrypted = protection.CreateProtector(Purpose, scope).Protect(bytes);
            // Same directory so the rename is atomic. A concurrent reader sees a complete file.
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temp, encrypted, ct);
                ct.ThrowIfCancellationRequested();
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        catch (Exception e) when (Unavailable(e))
        {
            logger.LogWarning("Production supply checkpoint not saved ({ErrorType}).", e.GetType().Name);
        }
    }

    private static bool Unavailable(Exception e) => e is IOException or UnauthorizedAccessException or
        CryptographicException or JsonException or NotSupportedException or ArgumentException or InvalidOperationException;
}
