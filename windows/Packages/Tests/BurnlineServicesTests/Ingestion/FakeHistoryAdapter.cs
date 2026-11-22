//
//  FakeHistoryAdapter.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Text;
using BurnlineCore.Models;
using BurnlineCore.Usage;
using BurnlineProviders.Adapter;
using BurnlineStore.Ingestion;

namespace BurnlineServicesTests.Ingestion;

/// <summary>
/// An adapter with no provider of its own: every complete line of every
/// <c>.jsonl</c> file under its directory is one usage record, written as
/// <c>id timestamp</c>. It honours the adapter contract honestly — files in a
/// stable order, parsing from an offset, a final line without its newline left
/// for the next pass — so the ingestion actor's own behaviour is what the
/// tests measure.
/// </summary>
public sealed class FakeHistoryAdapter : IUsageProviderAdapter
{
    private readonly string directory;
    private readonly ProviderDetection detection;
    private readonly Func<string, long, string?, ParseOutput>? parse;

    public FakeHistoryAdapter(string directory,
                              Func<string, long, string?, ParseOutput>? parse = null,
                              ProviderDetection? detection = null)
    {
        this.directory = directory;
        this.parse = parse;
        this.detection = detection ?? (Directory.Exists(directory)
            ? ProviderDetection.Installed(directory)
            : ProviderDetection.NotInstalled());
    }

    public string Provider => "codex";
    public ProviderDetection Detect() => detection;
    public IReadOnlyList<string> WatchedDirectories() =>
        detection.Kind == ProviderDetectionKind.Installed ? [detection.DataDirectory!] : [];

    public IReadOnlyList<string> SourceFiles() =>
        Directory.GetFiles(directory, "*.jsonl").OrderBy(path => path, StringComparer.Ordinal).ToList();

    public ParseOutput Parse(string file, long offset, string? state)
    {
        if (parse is not null)
            return parse(file, offset, state);

        var output = new ParseOutput();
        byte[] remainder;
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
                                           FileShare.Read | FileShare.Write | FileShare.Delete, 1))
        {
            stream.Seek(offset, SeekOrigin.Begin);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            remainder = memory.ToArray();
        }

        // A final line without its newline may still be being written, so it
        // is left for the next pass, exactly as the contract requires.
        var consumed = 0;
        while (true)
        {
            var newline = Array.IndexOf(remainder, (byte)'\n', consumed);
            if (newline < 0)
                break;
            var line = Encoding.UTF8.GetString(remainder, consumed, newline - consumed);
            var recordStart = consumed;
            consumed = newline + 1;
            output.LinesRead++;
            var parts = line.Split(' ');
            if (parts.Length != 2 || !long.TryParse(parts[1], out var timestamp))
            {
                output.Record($"unparseable line: {parts[0]}", file, output.LinesRead);
                continue;
            }
            output.Records.Add(new IncomingUsage(
                sourceEventID: parts[0], sessionSourceID: "session", project: null, rawModel: "test-model",
                timestampUtcSeconds: timestamp, tokens: new TokenCounts(input: 1_000, output: 200),
                serviceTier: null, sourceType: "test", file: file, schemaVersion: "1",
                offset: offset + recordStart));
        }
        output.EndOffset = offset + consumed;
        return output;
    }

    /// <summary>Writes <paramref name="lines"/> "id timestamp" lines, one
    /// id per line.</summary>
    public static void WriteFile(string path, int count, long firstTimestamp, long step = 60,
                                 string prefix = "e")
    {
        using var writer = new StreamWriter(path, append: false);
        for (var index = 0; index < count; index++)
            writer.WriteLine($"{prefix}{index} {firstTimestamp + index * step}");
    }
}
