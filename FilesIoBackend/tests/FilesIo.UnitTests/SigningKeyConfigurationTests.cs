using Amazon.SecretsManager.Model;
using FilesIo.Infrastructure.Downloads;
using Microsoft.Extensions.Configuration;

namespace FilesIo.UnitTests;

public sealed class SigningKeyConfigurationTests
{
    private static IConfigurationRoot Build(Dictionary<string, string?> settings, Func<string, string, string> fetch)
    {
        var builder = new ConfigurationBuilder().AddInMemoryCollection(settings);
        var current = builder.Build();
        return builder.AddCloudFrontSigningKey(current, fetch).Build();
    }

    [Fact]
    public void Loads_the_pem_from_the_configured_secret()
    {
        (string Id, string Region)? requested = null;

        var config = Build(
            new() { [SigningKeyConfiguration.SecretIdKey] = "arn:secret", ["Storage:Region"] = "eu-central-1" },
            (id, region) =>
            {
                requested = (id, region);
                return "-----BEGIN PRIVATE KEY-----x";
            });

        Assert.Equal(("arn:secret", "eu-central-1"), requested);
        Assert.Equal("-----BEGIN PRIVATE KEY-----x", config[SigningKeyConfiguration.PemKey]);
    }

    [Fact]
    public void Does_nothing_without_a_secret_id_or_when_a_pem_is_given()
    {
        var calls = 0;
        string Fetch(string id, string region)
        {
            calls++;
            return "x";
        }

        Build([], Fetch);
        Build(new() { [SigningKeyConfiguration.SecretIdKey] = "id", [SigningKeyConfiguration.PemKey] = "local" }, Fetch);

        Assert.Equal(0, calls);
    }

    [Fact]
    public void Missing_secret_fails_with_an_actionable_message()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Build(
            new() { [SigningKeyConfiguration.SecretIdKey] = "id" },
            (_, _) => throw new ResourceNotFoundException("Secrets Manager can't find the specified secret value")));

        Assert.Contains("upload-signing-key.sh", ex.Message, StringComparison.Ordinal);
    }
}
