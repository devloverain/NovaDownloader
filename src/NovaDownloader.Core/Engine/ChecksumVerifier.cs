using System.Security.Cryptography;

namespace NovaDownloader.Core.Engine;

public enum ChecksumAlgorithm
{
    Sha256,
    Sha1,
    Md5
}

public sealed record ChecksumResult(
    bool Success,
    ChecksumAlgorithm Algorithm,
    string ComputedHash,
    string? ExpectedHash,
    bool? Matches,
    string? ErrorMessage = null);

/// <summary>
/// Streaming file hash computation and verification supporting MD5, SHA-1, and SHA-256.
/// </summary>
public static class ChecksumVerifier
{
    public static ChecksumAlgorithm ParseAlgorithm(string? algorithm, string? expectedHash = null)
    {
        if (!string.IsNullOrWhiteSpace(algorithm))
        {
            return algorithm.Trim().Replace("-", string.Empty).ToLowerInvariant() switch
            {
                "md5" => ChecksumAlgorithm.Md5,
                "sha1" => ChecksumAlgorithm.Sha1,
                _ => ChecksumAlgorithm.Sha256
            };
        }

        var len = expectedHash?.Trim().Length ?? 0;
        return len switch
        {
            32 => ChecksumAlgorithm.Md5,
            40 => ChecksumAlgorithm.Sha1,
            _ => ChecksumAlgorithm.Sha256
        };
    }

    public static async Task<ChecksumResult> ComputeAndVerifyAsync(
        string filePath,
        ChecksumAlgorithm algorithm,
        string? expectedHash = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new ChecksumResult(false, algorithm, string.Empty, expectedHash, null, "File not found.");
        }

        try
        {
            using HashAlgorithm hasher = algorithm switch
            {
                ChecksumAlgorithm.Md5 => MD5.Create(),
                ChecksumAlgorithm.Sha1 => SHA1.Create(),
                _ => SHA256.Create()
            };

            await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
            var hashBytes = await hasher.ComputeHashAsync(stream, cancellationToken);
            var computed = Convert.ToHexStringLower(hashBytes);

            string? normalizedExpected = string.IsNullOrWhiteSpace(expectedHash)
                ? null
                : expectedHash.Trim().Replace(" ", string.Empty).Replace(":", string.Empty).ToLowerInvariant();

            bool? matches = normalizedExpected == null
                ? null
                : string.Equals(computed, normalizedExpected, StringComparison.OrdinalIgnoreCase);

            return new ChecksumResult(true, algorithm, computed, normalizedExpected, matches);
        }
        catch (Exception ex)
        {
            return new ChecksumResult(false, algorithm, string.Empty, expectedHash, null, ex.Message);
        }
    }
}
