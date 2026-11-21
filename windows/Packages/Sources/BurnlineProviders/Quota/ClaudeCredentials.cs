//
//  ClaudeCredentials.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text.Json;
using BurnlineCore.Providers;
using BurnlineCore.Quota;
using BurnlineProviders.Adapter;

namespace BurnlineProviders.Quota;

/// <summary>
/// Where Claude Code's login is read from, at the moment it is needed.
///
/// The token is read for one request and dropped. Burnline never stores,
/// logs or renews it: renewing would write to Claude Code's own login, and
/// Burnline is read-only toward providers. An expired token is reported as
/// such, and Claude Code renews it the next time it runs.
/// </summary>
public interface IClaudeCredentialSource
{
    /// <summary>Reads the login, or throws <see cref="QuotaReadException"/> saying why not.</summary>
    ClaudeLogin Login(long now);
}

/// <summary>
/// What one read of Claude Code's login gives: the token for one request,
/// and the plan it belongs to, which Claude's usage endpoint does not
/// report.
/// </summary>
public sealed record ClaudeLogin(SecretString Token, string? Plan = null);

/// <summary>
/// Claude Code's login as it stores it. Where Claude Code has no system
/// credential store it writes this file; Windows is one of those places.
/// Only the fields Burnline needs are decoded; the refresh token is never
/// read into memory as a value.
/// </summary>
internal static class ClaudeStoredLogin
{
    public static ClaudeLogin Parse(byte[] data, long now)
    {
        ClaudeStoredLoginDto? login;
        try
        {
            login = JsonSerializer.Deserialize(data, ClaudeQuotaJsonContext.Default.ClaudeStoredLoginDto);
        }
        catch (JsonException)
        {
            throw new QuotaReadException(QuotaReadError.Malformed("Claude Code's stored login"));
        }
        if (string.IsNullOrEmpty(login?.ClaudeAiOauth?.AccessToken))
            throw new QuotaReadException(
                QuotaReadError.NotSignedIn("Claude Code is not signed in with a Claude account."));
        if (login.ClaudeAiOauth?.ExpiresAt is long expiresAt && expiresAt / 1_000 <= now)
            throw new QuotaReadException(QuotaReadError.CredentialExpired());
        string? plan = login.ClaudeAiOauth?.SubscriptionType;
        if (string.IsNullOrEmpty(plan)) plan = null;
        return new ClaudeLogin(new SecretString(login.ClaudeAiOauth!.AccessToken!), plan);
    }
}

/// <summary>
/// Claude Code's login from the .credentials.json Claude Code writes where
/// it has no system credential store. The login file's real location is
/// verified against a signed-in install when one exists; until then this
/// reads the documented home.
/// </summary>
public sealed class FileClaudeCredentials : IClaudeCredentialSource
{
    private readonly IReadOnlyList<string> files;

    public FileClaudeCredentials(IReadOnlyDictionary<string, string?>? environment = null)
        : this(ProviderHomes.Claude(environment ?? ProcessEnvironment.Variables())
            .Select(home => Path.Combine(home, ".credentials.json")).ToList())
    {
    }

    internal FileClaudeCredentials(IReadOnlyList<string> files) => this.files = files;

    public ClaudeLogin Login(long now)
    {
        foreach (var file in files)
        {
            if (!File.Exists(file)) continue;
            return ClaudeStoredLogin.Parse(File.ReadAllBytes(file), now);
        }
        throw new QuotaReadException(QuotaReadError.NotSignedIn("Claude Code is not signed in."));
    }
}
