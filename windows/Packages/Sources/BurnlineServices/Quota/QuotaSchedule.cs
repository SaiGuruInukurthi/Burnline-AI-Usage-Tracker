//
//  QuotaSchedule.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using BurnlineCore.Quota;

namespace BurnlineServices.Quota;

/// <summary>
/// When to read a provider's quota next. Conservative by design: the
/// provider is never hammered, reads slow down when nothing is happening and
/// on battery, and back off after failures.
/// </summary>
public static class QuotaSchedule
{
    /// <summary>Between reads while the provider is in use.</summary>
    public const long ActiveIntervalSeconds = 5 * 60;
    /// <summary>Between reads when it is not.</summary>
    public const long IdleIntervalSeconds = 15 * 60;
    /// <summary>Between reads while a window is nearly spent, when a reset matters most.</summary>
    public const long CriticalIntervalSeconds = 2 * 60;
    /// <summary>How much longer intervals get on battery. Not applied near a limit.</summary>
    public const long BatteryFactor = 2;
    /// <summary>Usage this recent counts as in use.</summary>
    public const long ActivityWindowSeconds = 10 * 60;
    /// <summary>The first wait after a failure, doubled after each further one.</summary>
    public const long FirstBackoffSeconds = 60;
    public const long MaximumBackoffSeconds = 30 * 60;
    /// <summary>How long after a reset time to read, so the provider has had
    /// time to begin the new window.</summary>
    public const long ResetGraceSeconds = 30;

    public sealed record Inputs(
        long? LastAttemptSeconds,
        int ConsecutiveFailures,
        long? LastUsageSeconds,
        bool NearLimit,
        bool OnBattery,
        long? NextResetSeconds);

    public static long Next(Inputs inputs, long now)
    {
        if (inputs.LastAttemptSeconds is not long last) return now;
        if (inputs.ConsecutiveFailures > 0)
        {
            int doublings = Math.Min(inputs.ConsecutiveFailures - 1, 10);
            return last + Math.Min(FirstBackoffSeconds << doublings, MaximumBackoffSeconds);
        }
        bool active = inputs.LastUsageSeconds is long usage && now - usage <= ActivityWindowSeconds;
        long interval = inputs.NearLimit ? CriticalIntervalSeconds
            : active ? ActiveIntervalSeconds
            : IdleIntervalSeconds;
        if (inputs.OnBattery && !inputs.NearLimit) interval *= BatteryFactor;
        long due = last + interval;
        // A reset that lands before the next read is confirmed as soon as it
        // happens, never assumed from the clock.
        if (inputs.NextResetSeconds is long reset && reset + ResetGraceSeconds > last)
            due = Math.Min(due, reset + ResetGraceSeconds);
        return due;
    }
}
