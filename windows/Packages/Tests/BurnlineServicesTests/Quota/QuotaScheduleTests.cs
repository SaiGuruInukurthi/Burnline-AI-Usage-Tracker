//
//  QuotaScheduleTests.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineServices.Quota;
using Xunit;

namespace BurnlineServicesTests.Quota;

public sealed class QuotaScheduleTests
{
    private const long T0 = 1_795_000_000;

    [Fact(DisplayName = "A provider never read is due at once")]
    public void a_provider_never_read_is_due_at_once()
    {
        var due = QuotaSchedule.Next(new QuotaSchedule.Inputs(
            LastAttemptSeconds: null, ConsecutiveFailures: 0, LastUsageSeconds: null,
            NearLimit: false, OnBattery: false, NextResetSeconds: null), T0);
        Assert.Equal(T0, due);
    }

    [Fact(DisplayName = "Idle reads are fifteen minutes apart, and activity brings them to five")]
    public void idle_reads_are_fifteen_minutes_apart_and_activity_brings_them_to_five()
    {
        var idle = QuotaSchedule.Next(new QuotaSchedule.Inputs(
            T0, 0, LastUsageSeconds: null, NearLimit: false, OnBattery: false, NextResetSeconds: null), T0 + 60);
        Assert.Equal(T0 + QuotaSchedule.IdleIntervalSeconds, idle);

        var active = QuotaSchedule.Next(new QuotaSchedule.Inputs(
            T0, 0, T0 + 60, NearLimit: false, OnBattery: false, NextResetSeconds: null), T0 + 60);
        Assert.Equal(T0 + QuotaSchedule.ActiveIntervalSeconds, active);
    }

    [Fact(DisplayName = "A window nearly spent is read every two minutes, on battery too")]
    public void a_window_nearly_spent_is_read_every_two_minutes_on_battery_too()
    {
        var near = QuotaSchedule.Next(new QuotaSchedule.Inputs(
            T0, 0, LastUsageSeconds: null, NearLimit: true, OnBattery: true, NextResetSeconds: null), T0 + 60);
        Assert.Equal(T0 + QuotaSchedule.CriticalIntervalSeconds, near);
    }

    [Fact(DisplayName = "Battery doubles the wait, but never near a limit")]
    public void battery_doubles_the_wait_but_never_near_a_limit()
    {
        var onBattery = QuotaSchedule.Next(new QuotaSchedule.Inputs(
            T0, 0, LastUsageSeconds: null, NearLimit: false, OnBattery: true, NextResetSeconds: null), T0 + 60);
        Assert.Equal(T0 + 2 * QuotaSchedule.IdleIntervalSeconds, onBattery);

        var active = QuotaSchedule.Next(new QuotaSchedule.Inputs(
            T0, 0, T0 + 60, NearLimit: false, OnBattery: true, NextResetSeconds: null), T0 + 60);
        Assert.Equal(T0 + 2 * QuotaSchedule.ActiveIntervalSeconds, active);
    }

    [Fact(DisplayName = "Failures back off by doubling, capped at half an hour")]
    public void failures_back_off_by_doubling_capped_at_half_an_hour()
    {
        long First(int failures) => QuotaSchedule.Next(new QuotaSchedule.Inputs(
            T0, failures, LastUsageSeconds: null, NearLimit: false, OnBattery: false, NextResetSeconds: null),
            T0 + 60);

        Assert.Equal(T0 + 60, First(1));
        Assert.Equal(T0 + 120, First(2));
        Assert.Equal(T0 + 240, First(3));
        Assert.Equal(T0 + QuotaSchedule.MaximumBackoffSeconds, First(11));
        Assert.Equal(T0 + QuotaSchedule.MaximumBackoffSeconds, First(20));
    }

    [Fact(DisplayName = "A reset time lands in the schedule, just past its grace")]
    public void a_reset_time_lands_in_the_schedule_just_past_its_grace()
    {
        // A window resetting ten minutes from now is confirmed then, which is
        // sooner than the next idle read.
        var due = QuotaSchedule.Next(new QuotaSchedule.Inputs(
            T0, 0, LastUsageSeconds: null, NearLimit: false, OnBattery: false, NextResetSeconds: T0 + 600),
            T0 + 60);
        Assert.Equal(T0 + 600 + QuotaSchedule.ResetGraceSeconds, due);

        // One already past the last attempt waits only for its grace.
        var imminent = QuotaSchedule.Next(new QuotaSchedule.Inputs(
            T0, 0, LastUsageSeconds: null, NearLimit: false, OnBattery: false, NextResetSeconds: T0 + 30),
            T0 + 60);
        Assert.Equal(T0 + 30 + QuotaSchedule.ResetGraceSeconds, imminent);

        // A reset farther out than the idle read changes nothing: the clamp
        // only pulls a read earlier, never pushes it later.
        var farOut = QuotaSchedule.Next(new QuotaSchedule.Inputs(
            T0, 0, LastUsageSeconds: null, NearLimit: false, OnBattery: false, NextResetSeconds: T0 + 3_600),
            T0 + 60);
        Assert.Equal(T0 + QuotaSchedule.IdleIntervalSeconds, farOut);
    }
}
