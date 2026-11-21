//
//  QuotaReader.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Quota;

namespace BurnlineProviders.Quota;

/// <summary>Why a quota read failed, in words fit to show. None carries a
/// credential or a response body, so any of them can be logged.</summary>
public enum QuotaReadErrorKind
{
    /// <summary>The provider's tool is not on this machine.</summary>
    NotInstalled,
    /// <summary>Not signed in, or Burnline was not allowed to read the login.</summary>
    NotSignedIn,
    /// <summary>The login has expired. The provider's tool renews it when
    /// next used; Burnline never does.</summary>
    CredentialExpired,
    /// <summary>No answer: offline, timed out, or the service failed.</summary>
    Unreachable,
    /// <summary>The provider asked Burnline to slow down.</summary>
    RateLimited,
    /// <summary>The account has no subscription limits, such as one using an API key.</summary>
    Unsupported,
    /// <summary>The answer was not in a shape Burnline understands, so the
    /// provider has likely changed it.</summary>
    Malformed,
}

public readonly record struct QuotaReadError(QuotaReadErrorKind Kind, string? Detail)
{
    public static QuotaReadError NotInstalled(string tool) =>
        new(QuotaReadErrorKind.NotInstalled, tool);

    public static QuotaReadError NotSignedIn(string detail) =>
        new(QuotaReadErrorKind.NotSignedIn, detail);

    public static QuotaReadError CredentialExpired() =>
        new(QuotaReadErrorKind.CredentialExpired, null);

    public static QuotaReadError Unreachable(string detail) =>
        new(QuotaReadErrorKind.Unreachable, detail);

    public static QuotaReadError RateLimited() =>
        new(QuotaReadErrorKind.RateLimited, null);

    public static QuotaReadError Unsupported(string detail) =>
        new(QuotaReadErrorKind.Unsupported, detail);

    public static QuotaReadError Malformed(string detail) =>
        new(QuotaReadErrorKind.Malformed, detail);

    public string Reason => Kind switch
    {
        QuotaReadErrorKind.NotInstalled when Detail is string tool => $"{tool} is not installed.",
        QuotaReadErrorKind.NotSignedIn => Detail ?? "",
        QuotaReadErrorKind.CredentialExpired => "The login has expired. Using the tool again renews it.",
        QuotaReadErrorKind.Unreachable => $"Could not reach the provider: {Detail}.",
        QuotaReadErrorKind.RateLimited => "The provider asked Burnline to check less often.",
        QuotaReadErrorKind.Unsupported => Detail ?? "",
        QuotaReadErrorKind.Malformed => $"The provider's answer was not understood: {Detail}.",
        _ => "",
    };

    /// <summary>Whether trying another source could help. An account
    /// without limits has none to find.</summary>
    public bool WorthFallingBack => Kind != QuotaReadErrorKind.Unsupported;
}

/// <summary>The read failed; the error says why, in words fit to show.</summary>
public sealed class QuotaReadException(QuotaReadError error) : Exception(error.Reason)
{
    public QuotaReadError Error { get; } = error;
}

/// <summary>
/// One way of reading a provider's quota. The rest of Burnline does not
/// care whether it asks the provider's own tool or its usage endpoint.
///
/// Quota reading is more fragile than reading history: every source here is
/// one the provider may change without notice, so each is isolated behind
/// this interface and fails as a reason to show, never a crash.
/// </summary>
public interface IQuotaReader
{
    string Provider { get; }

    /// <summary>Reads the quota, or throws <see cref="QuotaReadException"/> saying why not.</summary>
    Task<QuotaReading> ReadAsync();
}

/// <summary>
/// Tries each reader in turn and returns the first answer, so a source that
/// fails or is withheld has a fallback. If every reader fails, the first
/// one's error is the one reported, since it is the preferred source.
/// </summary>
public sealed class FallbackQuotaReader : IQuotaReader
{
    private readonly IReadOnlyList<IQuotaReader> readers;

    public FallbackQuotaReader(IReadOnlyList<IQuotaReader> readers)
    {
        if (readers.Count == 0 || readers.Select(reader => reader.Provider).Distinct().Count() != 1)
            throw new ArgumentException("a fallback chain reads one provider");
        this.readers = readers;
        Provider = readers[0].Provider;
    }

    public string Provider { get; }

    public async Task<QuotaReading> ReadAsync()
    {
        QuotaReadError? first = null;
        foreach (var reader in readers)
        {
            try
            {
                return await reader.ReadAsync();
            }
            catch (QuotaReadException failure)
            {
                first ??= failure.Error;
                if (!failure.Error.WorthFallingBack) break;
            }
        }
        throw new QuotaReadException(first!.Value);
    }
}
