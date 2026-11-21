//
//  PowerSource.cs
//  Burnline (Windows port)
//
//  Copyright (C) 2026 Challapalli Harshavardhan Reddy
//  Licensed under the GNU Affero General Public License v3. See LICENSE and NOTICE.
//

using System.Runtime.InteropServices;

namespace BurnlineServices.Quota;

/// <summary>Whether the machine is running on battery.</summary>
public interface IPowerSource
{
    bool OnBattery { get; }
}

/// <summary>
/// The real power source, from the system's power status. Battery saver
/// counts as battery, the way the Mac counts its Low Power Mode; a desktop
/// that cannot report a battery is on power.
/// </summary>
public sealed class SystemPowerSource : IPowerSource
{
    public bool OnBattery
    {
        get
        {
            var status = new SYSTEM_POWER_STATUS();
            try
            {
                if (!GetSystemPowerStatus(ref status)) return false;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            const byte offline = 0;
            const byte batterySaver = 8;
            return status.ACLineStatus == offline || (status.BatteryFlag & batterySaver) != 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte Reserved1;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(ref SYSTEM_POWER_STATUS status);
}
