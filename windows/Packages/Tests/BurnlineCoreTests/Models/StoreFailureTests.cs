//
//  StoreFailureTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Models;
using Xunit;

namespace BurnlineCoreTests.Models;

/// <summary>
/// A store failure is said in words the interface can show as they are,
/// and each case says honestly whether trying again or restoring can
/// help.
/// </summary>
public sealed class StoreFailureTests
{
    [Fact(DisplayName = "every failure is titled in the interface's own words")]
    public void EveryFailureIsTitledInTheInterfacesOwnWords()
    {
        Assert.Equal("The disk is full", new StoreFailure.DiskFull().Title);
        Assert.Equal("Burnline\u2019s database cannot be read", new StoreFailure.Corrupt().Title);
        Assert.Equal("Burnline could not update its database",
                     new StoreFailure.MigrationFailed("C:\\backups\\copy.sqlite").Title);
        Assert.Equal("Burnline is already running", new StoreFailure.AnotherInstance().Title);
        Assert.Equal("This database is from a newer Burnline",
                     new StoreFailure.NewerVersion(15, 14).Title);
        Assert.Equal("Burnline\u2019s database could not be opened", new StoreFailure.Other("nope").Title);
    }

    [Fact(DisplayName = "the cause fits in a sentence after 'New usage is not being saved'")]
    public void TheCauseFitsInASentence()
    {
        Assert.Equal("the disk is full", new StoreFailure.DiskFull().Cause);
        Assert.Equal("Burnline\u2019s database is damaged", new StoreFailure.Corrupt().Cause);
        Assert.Equal("an update to Burnline\u2019s database failed", new StoreFailure.MigrationFailed(null).Cause);
        Assert.Equal("another copy of Burnline is writing", new StoreFailure.AnotherInstance().Cause);
        Assert.Equal("the database is from a newer Burnline", new StoreFailure.NewerVersion(15, 14).Cause);
        Assert.Equal("disk I/O error 1117", new StoreFailure.Other("disk I/O error 1117").Cause);
    }

    [Fact(DisplayName = "the explanation says what happened to the history and what can be done")]
    public void TheExplanationSaysWhatHappenedAndWhatCanBeDone()
    {
        Assert.StartsWith("New usage is not being saved.", new StoreFailure.DiskFull().Explanation);
        Assert.Contains("free some space and try again", new StoreFailure.DiskFull().Explanation);

        var unbacked = new StoreFailure.MigrationFailed(null).Explanation;
        Assert.DoesNotContain("A copy was taken", unbacked);

        var backed = new StoreFailure.MigrationFailed("C:\\backups\\copy.sqlite").Explanation;
        Assert.Contains("A copy was taken just before it, and can be restored.", backed);
        Assert.EndsWith("Try again, or restore that copy.", backed);

        var newer = new StoreFailure.NewerVersion(15, 14).Explanation;
        Assert.Contains("database version 15", newer);
        Assert.Contains("reads up to 14", newer);

        var other = new StoreFailure.Other("disk I/O error 1117").Explanation;
        Assert.Equal("SQLite reported: disk I/O error 1117. Nothing was changed.", other);
    }

    [Fact(DisplayName = "restoring is offered only where a backup helps")]
    public void RestoringIsOfferedOnlyWhereABackupHelps()
    {
        Assert.False(new StoreFailure.DiskFull().OffersRestore);
        Assert.True(new StoreFailure.Corrupt().OffersRestore);
        Assert.True(new StoreFailure.MigrationFailed(null).OffersRestore);
        Assert.False(new StoreFailure.AnotherInstance().OffersRestore);
        Assert.False(new StoreFailure.NewerVersion(15, 14).OffersRestore);
        Assert.False(new StoreFailure.Other("nope").OffersRestore);
    }

    [Fact(DisplayName = "retrying makes sense only where the cause can pass")]
    public void RetryingMakesSenseOnlyWhereTheCauseCanPass()
    {
        Assert.True(new StoreFailure.DiskFull().CanRetry);
        Assert.False(new StoreFailure.Corrupt().CanRetry);
        Assert.True(new StoreFailure.MigrationFailed(null).CanRetry);
        Assert.False(new StoreFailure.AnotherInstance().CanRetry);
        Assert.False(new StoreFailure.NewerVersion(15, 14).CanRetry);
        Assert.True(new StoreFailure.Other("nope").CanRetry);
    }
}
