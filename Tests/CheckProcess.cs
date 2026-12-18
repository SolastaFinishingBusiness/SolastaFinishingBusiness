using System;
using System.Runtime.InteropServices;

// Keep native faults and worker-thread errors from opening a dialog during unattended console
// checks. These settings apply only to this process and never change machine-wide reporting.
internal static class CheckProcess
{
    [DllImport("kernel32.dll")]
    private static extern uint GetErrorMode();

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    [DllImport("kernel32.dll")]
    private static extern int WerSetFlags(uint flags);

    internal static void Initialize()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        const uint failCriticalErrors = 1, noGpFaultBox = 2, noOpenFileBox = 0x8000, noReportingUi = 32;
        SetErrorMode(GetErrorMode() | failCriticalErrors | noGpFaultBox | noOpenFileBox);
        Marshal.ThrowExceptionForHR(WerSetFlags(noReportingUi));
    }
}
