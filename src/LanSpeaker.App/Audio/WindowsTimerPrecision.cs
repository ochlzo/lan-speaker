using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LanSpeaker.App.Audio;

/// <summary>
/// Opts this windowless tray app out of Windows 11 background timer-resolution throttling
/// (PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION and EcoQoS) and wraps the Windows 10/11
/// high-resolution waitable timer so 5.8 ms VBAN packet pacing stays accurate at low CPU usage.
/// </summary>
internal static class WindowsTimerPrecision
{
    private const int ProcessPowerThrottling = 4;
    private const uint ProcessPowerThrottlingExecutionSpeed = 0x1;
    private const uint ProcessPowerThrottlingIgnoreTimerResolution = 0x4;

    private const uint CreateWaitableTimerManualReset = 0x00000001;
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerAllAccess = 0x1F0003;
    private const uint WaitObject0 = 0x00000000;
    private const uint Infinite = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(
        nint hProcess,
        int processInformationClass,
        ref ProcessPowerThrottlingState processInformation,
        uint processInformationSize);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWaitableTimerExW(
        nint lpTimerAttributes,
        string? lpTimerName,
        uint dwFlags,
        uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimerEx(
        nint hTimer,
        ref long lpDueTime,
        int lPeriod,
        nint pfnCompletionRoutine,
        nint lpArgToCompletionRoutine,
        nint reason,
        uint tolerableDelay);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForMultipleObjects(
        uint nCount,
        nint[] lpHandles,
        [MarshalAs(UnmanagedType.Bool)] bool bWaitAll,
        uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    /// <summary>
    /// Disables Windows 11 timer-resolution throttling and EcoQoS for this process so
    /// timeBeginPeriod(1) and high-resolution timers are honored even with no visible window.
    /// </summary>
    public static bool DisableBackgroundTimerThrottling()
    {
        try
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = 1,
                ControlMask = ProcessPowerThrottlingExecutionSpeed | ProcessPowerThrottlingIgnoreTimerResolution,
                StateMask = 0 // Explicitly disable both EcoQoS and IgnoreTimerResolution
            };

            return SetProcessInformation(
                Process.GetCurrentProcess().Handle,
                ProcessPowerThrottling,
                ref state,
                (uint)Marshal.SizeOf<ProcessPowerThrottlingState>());
        }
        catch
        {
            return false;
        }
    }

    internal sealed class HighResolutionWaitTimer : IDisposable
    {
        private nint _timerHandle;
        private readonly EventWaitHandle _stopEvent;
        private readonly nint[] _waitHandles;
        private bool _disposed;

        public bool IsHighResolution { get; }

        public HighResolutionWaitTimer(EventWaitHandle stopEvent)
        {
            _stopEvent = stopEvent ?? throw new ArgumentNullException(nameof(stopEvent));

            _timerHandle = CreateWaitableTimerExW(
                nint.Zero,
                null,
                CreateWaitableTimerManualReset | CreateWaitableTimerHighResolution,
                TimerAllAccess);

            if (_timerHandle != nint.Zero)
            {
                IsHighResolution = true;
            }
            else
            {
                // Fallback on older Windows versions that do not support HIGH_RESOLUTION.
                _timerHandle = CreateWaitableTimerExW(
                    nint.Zero,
                    null,
                    CreateWaitableTimerManualReset,
                    TimerAllAccess);
                IsHighResolution = false;
            }

            _waitHandles = _timerHandle != nint.Zero
                ? [_stopEvent.SafeWaitHandle.DangerousGetHandle(), _timerHandle]
                : Array.Empty<nint>();
        }

        /// <summary>
        /// Waits for <paramref name="milliseconds"/> using the kernel high-resolution waitable timer,
        /// returning true if <see cref="_stopEvent"/> was signaled early.
        /// </summary>
        public bool WaitOrStop(double milliseconds)
        {
            if (_disposed || milliseconds <= 0)
            {
                return _stopEvent.WaitOne(0);
            }

            if (_timerHandle == nint.Zero)
            {
                return _stopEvent.WaitOne(Math.Max(1, (int)milliseconds));
            }

            // Negative value = relative due time in 100-nanosecond intervals.
            long dueTime100Ns = -(long)(milliseconds * 10_000.0);
            if (dueTime100Ns >= 0)
            {
                dueTime100Ns = -10_000; // 1 ms minimum relative wait
            }

            if (!SetWaitableTimerEx(_timerHandle, ref dueTime100Ns, 0, nint.Zero, nint.Zero, nint.Zero, 0))
            {
                return _stopEvent.WaitOne(Math.Max(1, (int)milliseconds));
            }

            bool refAdded = false;
            try
            {
                _stopEvent.SafeWaitHandle.DangerousAddRef(ref refAdded);
                uint result = WaitForMultipleObjects(2, _waitHandles, bWaitAll: false, Infinite);
                return result == WaitObject0; // Index 0 == stop event
            }
            finally
            {
                if (refAdded)
                {
                    _stopEvent.SafeWaitHandle.DangerousRelease();
                }
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_timerHandle != nint.Zero)
            {
                CloseHandle(_timerHandle);
                _timerHandle = nint.Zero;
            }
        }
    }
}
