//
//  ImportResult.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;

namespace BurnlineCore.Usage;

/// <summary>
/// What one sync did, for provider health and for the import summary.
/// </summary>
public sealed class ImportResult
{
    public string Provider { get; }
    public ProviderDetection Detection { get; }
    public int FilesRead { get; set; }
    /// <summary>Files skipped because nothing changed since the last pass.</summary>
    public int FilesUnchanged { get; set; }
    public int UnreadableFiles { get; set; }
    public int LinesRead { get; set; }
    public int RecordsParsed { get; set; }
    /// <summary>New events, plus stored events replaced by a more complete copy.</summary>
    public int EventsWritten { get; set; }
    /// <summary>Lines skipped or patched, including any beyond the per-file detail cap.</summary>
    public int Issues { get; set; }

    public ImportResult(string provider, ProviderDetection detection)
    {
        Provider = provider;
        Detection = detection;
    }
}
