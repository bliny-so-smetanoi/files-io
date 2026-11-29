using Amazon;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Microsoft.Extensions.Configuration;

namespace FilesIo.Infrastructure.Downloads;

/// <summary>
/// Loads the CloudFront private key from AWS Secrets Manager at startup, so the key never appears in
/// environment variables, files, container metadata or Terraform state. Uses the instance role.
/// Rotating the key requires a restart (every deployment restarts the container).
/// </summary>
public static class SigningKeyConfiguration
{
    public const string SecretIdKey = "Downloads:CloudFrontPrivateKeySecretId";
    public const string PemKey = "Downloads:CloudFrontPrivateKeyPem";

    public static IConfigurationBuilder AddCloudFrontSigningKeyFromSecretsManager(this IConfigurationManager configuration) =>
        configuration.AddCloudFrontSigningKey(configuration, FetchFromSecretsManager);

    /// <summary>Testable core: <paramref name="fetch"/> receives (secretId, region) and returns the PEM.</summary>
    public static IConfigurationBuilder AddCloudFrontSigningKey(
        this IConfigurationBuilder builder, IConfiguration current, Func<string, string, string> fetch)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(fetch);

        var secretId = current[SecretIdKey];
        if (string.IsNullOrWhiteSpace(secretId) || !string.IsNullOrWhiteSpace(current[PemKey]))
        {
            return builder; // not configured, or a key was supplied directly (local development)
        }

        var region = current["Storage:Region"] ?? "eu-central-1";
        string pem;
        try
        {
            pem = fetch(secretId, region);
        }
        catch (Exception ex) when (ex is AmazonSecretsManagerException or Amazon.Runtime.AmazonClientException)
        {
            // Message only names the setting; never the secret value.
            throw new InvalidOperationException(
                $"Cannot read the CloudFront signing key from Secrets Manager ({SecretIdKey}). " +
                "Upload it with deploy/scripts/upload-signing-key.sh and check the instance role.", ex);
        }

        return builder.AddInMemoryCollection([new KeyValuePair<string, string?>(PemKey, pem)]);
    }

    private static string FetchFromSecretsManager(string secretId, string region)
    {
        using var client = new AmazonSecretsManagerClient(RegionEndpoint.GetBySystemName(region));
        var response = client.GetSecretValueAsync(new GetSecretValueRequest { SecretId = secretId })
            .GetAwaiter().GetResult();
        return response.SecretString
            ?? throw new InvalidOperationException($"{SecretIdKey} must contain the PEM as a string secret.");
    }
}
