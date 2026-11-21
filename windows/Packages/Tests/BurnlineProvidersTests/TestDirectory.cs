//
//  TestDirectory.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Runtime.CompilerServices;

namespace BurnlineProvidersTests;

/// <summary>
/// A scratch directory per test, under the approved temp root, removed on
/// dispose as a best effort. No test file lands anywhere it could be
/// mistaken for a user's.
/// </summary>
public sealed class TestDirectory : IDisposable
{
    public string Root { get; }

    public TestDirectory([CallerMemberName] string? test = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "opencode", "burnline-tests", $"{test}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
