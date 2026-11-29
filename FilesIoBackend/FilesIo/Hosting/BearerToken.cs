using System.Diagnostics.CodeAnalysis;

namespace FilesIo.Hosting;

internal static class BearerToken
{
    private const string Scheme = "Bearer ";

    public static bool TryRead(HttpRequest request, [NotNullWhen(true)] out string? token)
    {
        token = null;
        var header = request.Headers.Authorization;
        if (header.Count != 1)
        {
            return false;
        }

        var value = header[0];
        if (value is null || !value.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var candidate = value[Scheme.Length..].Trim();
        if (candidate.Length is 0 or > 256)
        {
            return false;
        }

        token = candidate;
        return true;
    }
}
