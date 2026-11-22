//
//  FileFactsTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineServices.Ingestion;
using BurnlineStore.Repositories;
using Xunit;

namespace BurnlineServicesTests.Ingestion;

public sealed class FileFactsTests : IDisposable
{
    private readonly TestDirectory scratch = new();

    [Fact(DisplayName = "Facts read the file's identity, size and timestamp")]
    public void FactsReadTheFilesIdentitySizeAndTimestamp()
    {
        var path = Path.Combine(scratch.Root, "a.jsonl");
        File.WriteAllText(path, "e0 1700000100\n");

        Assert.True(FileFacts.TryOpen(path, out var facts));
        Assert.True(facts.Inode != 0);
        Assert.Equal(14, facts.Size);
        Assert.NotNull(facts.ModifiedAtSeconds);
        Assert.NotNull(facts.ModifiedNanoseconds);

        // The same file read twice reports the same facts.
        Assert.True(FileFacts.TryOpen(path, out var again));
        Assert.Equal(facts, again);
    }

    [Fact(DisplayName = "A vanished file has no facts")]
    public void AVanishedFileHasNoFacts()
    {
        Assert.False(FileFacts.TryOpen(Path.Combine(scratch.Root, "gone.jsonl"), out _));
    }

    [Fact(DisplayName = "A resume with no saved state starts at the beginning")]
    public void AResumeWithNoSavedStateStartsAtTheBeginning()
    {
        var start = ResumePoint.From(saved: null, current: new FileFacts(1, 10, 5, 0), "unused");
        Assert.Equal(ResumePoint.Beginning, start);
    }

    [Fact(DisplayName = "The same file, grown, resumes at the saved offset, which may be zero")]
    public void TheSameFileGrownResumesAtTheSavedOffsetWhichMayBeZero()
    {
        var saved = new SourceState(providerKey: "codex", identifier: "file", inode: 7, fileSize: 100,
                                    lastModifiedAtSeconds: 500, lastOffset: 0,
                                    resumeState: "carry-me");
        var current = new FileFacts(7, 250, 600, 0);

        var start = ResumePoint.From(saved, current, "unused");

        // Offset zero needs no newline check: nothing was read, so nothing
        // can be resumed into.
        Assert.Equal(new ResumePoint(0, "carry-me"), start);
    }

    [Fact(DisplayName = "An unchanged file needs no read at all")]
    public void AnUnchangedFileNeedsNoReadAtAll()
    {
        var saved = new SourceState(providerKey: "codex", identifier: "file", inode: 7, fileSize: 100,
                                    lastModifiedAtSeconds: 500, lastOffset: 100,
                                    lastModifiedNanoseconds: 700);
        var current = new FileFacts(7, 100, 500, 700);

        Assert.Null(ResumePoint.From(saved, current, "unused"));
    }

    [Fact(DisplayName = "The same file rewritten in place is read from the start")]
    public void TheSameFileRewrittenInPlaceIsReadFromTheStart()
    {
        var saved = new SourceState(providerKey: "codex", identifier: "file", inode: 7, fileSize: 100,
                                    lastModifiedAtSeconds: 500, lastOffset: 100,
                                    resumeState: "carry");
        var current = new FileFacts(7, 100, 600, 0);

        Assert.Equal(ResumePoint.Beginning, ResumePoint.From(saved, current, "unused"));
    }

    [Fact(DisplayName = "EC-I2 a half-written line is not resumed into: an offset without a newline before it starts the file over")]
    public void AnOffsetWithoutANewlineBeforeItStartsTheFileOver()
    {
        // The saved offset falls mid-line: a rewrite, not an append.
        var path = Path.Combine(scratch.Root, "cut.jsonl");
        File.WriteAllText(path, "e0 1700000100");
        var saved = new SourceState(providerKey: "codex", identifier: path, inode: 7, fileSize: 4,
                                    lastModifiedAtSeconds: 500, lastOffset: 2);
        var current = new FileFacts(7, 13, 600, 0);

        Assert.Equal(ResumePoint.Beginning, ResumePoint.From(saved, current, path));
    }

    [Fact(DisplayName = "A grown file whose offset falls just after a newline resumes there")]
    public void AGrownFileWhoseOffsetFallsJustAfterANewlineResumesThere()
    {
        var path = Path.Combine(scratch.Root, "grew.jsonl");
        File.WriteAllText(path, "e0 1700000100\n");
        var saved = new SourceState(providerKey: "codex", identifier: path, inode: 7, fileSize: 4,
                                    lastModifiedAtSeconds: 500, lastOffset: 14,
                                    resumeState: "carry");
        var current = new FileFacts(7, 30, 600, 0);

        Assert.Equal(new ResumePoint(14, "carry"), ResumePoint.From(saved, current, path));
    }

    [Fact(DisplayName = "A different file at the same path is read from the start, however it grew")]
    public void ADifferentFileAtTheSamePathIsReadFromTheStart()
    {
        var saved = new SourceState(providerKey: "codex", identifier: "file", inode: 7, fileSize: 100,
                                    lastModifiedAtSeconds: 500, lastOffset: 100,
                                    resumeState: "carry");
        var current = new FileFacts(99, 250, 600, 0);

        Assert.Equal(ResumePoint.Beginning, ResumePoint.From(saved, current, "unused"));
    }

    [Fact(DisplayName = "A state saved without a file identity is never assumed to be the same file")]
    public void AStateSavedWithoutAFileIdentityIsNeverAssumedToBeTheSameFile()
    {
        var saved = new SourceState(providerKey: "codex", identifier: "file", inode: null, fileSize: 100,
                                    lastModifiedAtSeconds: 500, lastOffset: 100,
                                    resumeState: "carry");
        var current = new FileFacts(7, 100, 500, 700);

        // Not evidently the same file: re-read whole, which the uniqueness
        // constraint absorbs. This is also the WSL fallback (O6).
        Assert.Equal(ResumePoint.Beginning, ResumePoint.From(saved, current, "unused"));
    }

    [Fact(DisplayName = "A negative saved offset is never resumed at")]
    public void ANegativeSavedOffsetIsNeverResumedAt()
    {
        var saved = new SourceState(providerKey: "codex", identifier: "file", inode: 7, fileSize: 100,
                                    lastModifiedAtSeconds: 500, lastOffset: -1,
                                    resumeState: "carry");
        var current = new FileFacts(7, 250, 600, 0);

        Assert.Equal(ResumePoint.Beginning, ResumePoint.From(saved, current, "unused"));
    }

    public void Dispose() => scratch.Dispose();
}
