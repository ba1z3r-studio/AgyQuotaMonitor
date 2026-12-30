using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using AgyQuotaMonitor.Core.Models;
using Microsoft.Win32.SafeHandles;

namespace AgyQuotaMonitor.Core.Services;

/// <summary>
/// Executes console child processes on Windows inside an invisible Windows Pseudo Console (ConPTY)
/// bound to a Job Object so that child console processes never flash a console window and never
/// outlive the parent invocation.
/// </summary>
internal static class WindowsHeadlessProcessRunner
{
    private const uint HandleFlagInherit = 0x00000001;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private const uint CreateSuspended = 0x00000004;
    private const int StartfUseShowWindow = 0x00000001;
    private const int StartfUseStdHandles = 0x00000100;
    private const short SwHide = 0;

    private static readonly IntPtr ProcThreadAttributeHandleList = (IntPtr)0x00020002;
    private static readonly IntPtr ProcThreadAttributePseudoconsole = (IntPtr)0x00020016;

    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int JobObjectExtendedLimitInformationClass = 9;
    private static readonly TimeSpan PipeDrainSafetyTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Runs <paramref name="exePath"/> headlessly under ConPTY + Job Object on Windows.
    /// Returns <see langword="null"/> only if not running on Windows or ConPTY is unavailable.
    /// </summary>
    internal static async Task<AgyCliResult?> TryRunAsync(
        string exePath,
        string arguments,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return AgyCliResult.Failure("Quota check was cancelled.", errorKind: QuotaErrorKind.Cancelled);
        }

        return await RunWindowsAsync(exePath, arguments, workingDirectory, timeout, cancellationToken)
            .ConfigureAwait(false);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<AgyCliResult?> RunWindowsAsync(
        string exePath,
        string arguments,
        string workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        SafeFileHandle? ptyInRead = null;
        SafeFileHandle? ptyInWrite = null;
        SafeFileHandle? ptyOutRead = null;
        SafeFileHandle? ptyOutWrite = null;

        SafeFileHandle? stdInRead = null;
        SafeFileHandle? stdInWrite = null;
        SafeFileHandle? stdOutRead = null;
        SafeFileHandle? stdOutWrite = null;
        SafeFileHandle? stdErrRead = null;
        SafeFileHandle? stdErrWrite = null;

        IntPtr hPC = IntPtr.Zero;
        IntPtr hJob = IntPtr.Zero;
        IntPtr attrList = IntPtr.Zero;
        IntPtr handleListPtr = IntPtr.Zero;
        IntPtr hProcess = IntPtr.Zero;
        IntPtr hThread = IntPtr.Zero;

        try
        {
            var saNoInherit = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                bInheritHandle = false
            };

            var saInherit = new SECURITY_ATTRIBUTES
            {
                nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                bInheritHandle = true
            };

            if (!CreatePipe(out ptyInRead, out ptyInWrite, ref saNoInherit, 0) ||
                !CreatePipe(out ptyOutRead, out ptyOutWrite, ref saNoInherit, 0) ||
                !CreatePipe(out stdInRead, out stdInWrite, ref saInherit, 0) ||
                !CreatePipe(out stdOutRead, out stdOutWrite, ref saInherit, 0) ||
                !CreatePipe(out stdErrRead, out stdErrWrite, ref saInherit, 0))
            {
                return null;
            }

            // Close parent stdin write end immediately so child reads get EOF.
            stdInWrite.Dispose();
            stdInWrite = null;

            // Ensure parent read ends are not inherited by child processes.
            SetHandleInformation(stdOutRead, HandleFlagInherit, 0);
            SetHandleInformation(stdErrRead, HandleFlagInherit, 0);

            var hr = CreatePseudoConsole(new COORD { X = 120, Y = 30 }, ptyInRead, ptyOutWrite, 0, out hPC);
            if (hr != 0 || hPC == IntPtr.Zero)
            {
                hPC = IntPtr.Zero;
                return null;
            }

            // ConPTY duplicates these handles internally; dispose our copies so closing ConPTY signals EOF.
            ptyInRead.Dispose();
            ptyInRead = null;
            ptyOutWrite.Dispose();
            ptyOutWrite = null;

            hJob = CreateKillOnCloseJobObject();
            if (hJob == IntPtr.Zero)
            {
                return null;
            }

            var attrSize = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref attrSize);
            if (attrSize == IntPtr.Zero)
            {
                return null;
            }

            attrList = Marshal.AllocHGlobal(attrSize);
            if (!InitializeProcThreadAttributeList(attrList, 2, 0, ref attrSize))
            {
                Marshal.FreeHGlobal(attrList);
                attrList = IntPtr.Zero;
                return null;
            }

            // Win32 quirk: PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE takes hPC directly as lpValue.
            if (!UpdateProcThreadAttribute(
                    attrList,
                    0,
                    ProcThreadAttributePseudoconsole,
                    hPC,
                    (IntPtr)IntPtr.Size,
                    IntPtr.Zero,
                    IntPtr.Zero))
            {
                return null;
            }

            handleListPtr = Marshal.AllocHGlobal(3 * IntPtr.Size);
            Marshal.WriteIntPtr(handleListPtr, 0, stdInRead.DangerousGetHandle());
            Marshal.WriteIntPtr(handleListPtr, IntPtr.Size, stdOutWrite.DangerousGetHandle());
            Marshal.WriteIntPtr(handleListPtr, 2 * IntPtr.Size, stdErrWrite.DangerousGetHandle());

            if (!UpdateProcThreadAttribute(
                    attrList,
                    0,
                    ProcThreadAttributeHandleList,
                    handleListPtr,
                    (IntPtr)(3 * IntPtr.Size),
                    IntPtr.Zero,
                    IntPtr.Zero))
            {
                return null;
            }

            var si = new STARTUPINFOEX();
            si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            si.StartupInfo.dwFlags = StartfUseStdHandles | StartfUseShowWindow;
            si.StartupInfo.wShowWindow = SwHide;
            si.StartupInfo.hStdInput = stdInRead.DangerousGetHandle();
            si.StartupInfo.hStdOutput = stdOutWrite.DangerousGetHandle();
            si.StartupInfo.hStdError = stdErrWrite.DangerousGetHandle();
            si.lpAttributeList = attrList;

            var commandLineText = string.IsNullOrWhiteSpace(arguments)
                ? $"\"{exePath}\""
                : $"\"{exePath}\" {arguments}";
            var cmdLine = (commandLineText + '\0').ToCharArray();

            var launched = CreateProcessW(
                exePath,
                cmdLine,
                IntPtr.Zero,
                IntPtr.Zero,
                bInheritHandles: true,
                ExtendedStartupInfoPresent | CreateSuspended,
                IntPtr.Zero,
                workingDirectory,
                ref si,
                out var pi);

            var launchError = launched ? 0 : Marshal.GetLastWin32Error();

            // Clean up attribute list and handle list buffer immediately after CreateProcessW.
            DeleteProcThreadAttributeList(attrList);
            Marshal.FreeHGlobal(attrList);
            attrList = IntPtr.Zero;

            Marshal.FreeHGlobal(handleListPtr);
            handleListPtr = IntPtr.Zero;

            // Dispose parent copies of child-inherited handles so EOF works cleanly.
            stdInRead.Dispose();
            stdInRead = null;
            stdOutWrite.Dispose();
            stdOutWrite = null;
            stdErrWrite.Dispose();
            stdErrWrite = null;

            if (!launched)
            {
                return AgyCliResult.Failure(
                    $"Unable to launch {Path.GetFileName(exePath)}: Win32 error {launchError}.",
                    errorKind: QuotaErrorKind.ProcessLaunchFailed);
            }

            hProcess = pi.hProcess;
            hThread = pi.hThread;

            if (!AssignProcessToJobObject(hJob, hProcess))
            {
                var assignErr = Marshal.GetLastWin32Error();
                TerminateProcess(hProcess, 1);
                return AgyCliResult.Failure(
                    $"Unable to assign {Path.GetFileName(exePath)} to job object: Win32 error {assignErr}.",
                    errorKind: QuotaErrorKind.ProcessLaunchFailed);
            }

            var resumeResult = ResumeThread(hThread);
            if (resumeResult == unchecked((uint)-1))
            {
                var resumeErr = Marshal.GetLastWin32Error();
                TerminateProcess(hProcess, 1);
                return AgyCliResult.Failure(
                    $"Unable to resume {Path.GetFileName(exePath)}: Win32 error {resumeErr}.",
                    errorKind: QuotaErrorKind.ProcessLaunchFailed);
            }
            CloseHandle(hThread);
            hThread = IntPtr.Zero;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            var stdoutStream = new FileStream(stdOutRead, FileAccess.Read, bufferSize: 4096, isAsync: false);
            stdOutRead = null;
            var stderrStream = new FileStream(stdErrRead, FileAccess.Read, bufferSize: 4096, isAsync: false);
            stdErrRead = null;
            var ptyOutStream = new FileStream(ptyOutRead, FileAccess.Read, bufferSize: 4096, isAsync: false);
            ptyOutRead = null;

            var stdoutBuffer = new LockedTextBuffer();
            var stderrBuffer = new LockedTextBuffer();
            var stdoutTask = ReadTextChunksAsync(stdoutStream, stdoutBuffer);
            var stderrTask = ReadTextChunksAsync(stderrStream, stderrBuffer);
            var ptyDrainTask = DrainStreamAsync(ptyOutStream);

            var exitedBeforeTimeout = await WaitForProcessExitAsync(hProcess, timeoutCts.Token).ConfigureAwait(false);

            if (!exitedBeforeTimeout)
            {
                TerminateJobObject(hJob, 1);
                TerminateProcess(hProcess, 1);
                CloseHandle(hJob);
                hJob = IntPtr.Zero;

                ClosePseudoConsole(hPC);
                hPC = IntPtr.Zero;

                ptyInWrite.Dispose();
                ptyInWrite = null;

                await Task.WhenAll(
                    stdoutTask.WaitAsync(PipeDrainSafetyTimeout, CancellationToken.None),
                    stderrTask.WaitAsync(PipeDrainSafetyTimeout, CancellationToken.None),
                    ptyDrainTask.WaitAsync(PipeDrainSafetyTimeout, CancellationToken.None))
                    .ContinueWith(_ => { }, TaskScheduler.Default)
                    .ConfigureAwait(false);

                if (cancellationToken.IsCancellationRequested)
                {
                    return AgyCliResult.Failure("Quota check was cancelled.", errorKind: QuotaErrorKind.Cancelled);
                }

                var seconds = (int)Math.Ceiling(timeout.TotalSeconds);
                return AgyCliResult.Failure($"agy usage timed out after {seconds} seconds.", errorKind: QuotaErrorKind.Timeout);
            }

            var exitCode = GetExitCodeProcess(hProcess, out var rawExitCode) ? unchecked((int)rawExitCode) : 0;

            // Kill any lingering child processes (e.g., MCP servers) so inherited stdout/stderr handles close immediately.
            TerminateJobObject(hJob, 0);
            CloseHandle(hJob);
            hJob = IntPtr.Zero;

            ClosePseudoConsole(hPC);
            hPC = IntPtr.Zero;

            ptyInWrite.Dispose();
            ptyInWrite = null;

            try
            {
                await Task.WhenAll(stdoutTask, stderrTask, ptyDrainTask)
                    .WaitAsync(PipeDrainSafetyTimeout, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Bounded safety wait elapsed; proceed with whatever was already read.
            }

            var stdout = stdoutBuffer.GetText();
            var stderr = stderrBuffer.GetText();

            if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
            {
                var errDetail = string.IsNullOrWhiteSpace(stderr)
                    ? $"agy usage exited with code {exitCode}."
                    : stderr.Trim();
                return AgyCliResult.Failure(errDetail, exitCode, stdout, stderr);
            }

            return AgyCliResult.Success(exitCode, stdout, stderr);
        }
        finally
        {
            if (hThread != IntPtr.Zero)
            {
                CloseHandle(hThread);
            }

            if (hProcess != IntPtr.Zero)
            {
                CloseHandle(hProcess);
            }

            if (hJob != IntPtr.Zero)
            {
                TerminateJobObject(hJob, 1);
                CloseHandle(hJob);
            }

            if (hPC != IntPtr.Zero)
            {
                ClosePseudoConsole(hPC);
            }

            if (attrList != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attrList);
                Marshal.FreeHGlobal(attrList);
            }

            if (handleListPtr != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(handleListPtr);
            }

            ptyInRead?.Dispose();
            ptyInWrite?.Dispose();
            ptyOutRead?.Dispose();
            ptyOutWrite?.Dispose();
            stdInRead?.Dispose();
            stdInWrite?.Dispose();
            stdOutRead?.Dispose();
            stdOutWrite?.Dispose();
            stdErrRead?.Dispose();
            stdErrWrite?.Dispose();
        }
    }

    [SupportedOSPlatform("windows")]
    private static IntPtr CreateKillOnCloseJobObject()
    {
        var hJob = CreateJobObjectW(IntPtr.Zero, null);
        if (hJob == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                LimitFlags = JobObjectLimitKillOnJobClose
            }
        };

        var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var infoPtr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, infoPtr, fDeleteOld: false);
            if (!SetInformationJobObject(hJob, JobObjectExtendedLimitInformationClass, infoPtr, (uint)size))
            {
                CloseHandle(hJob);
                return IntPtr.Zero;
            }

            return hJob;
        }
        finally
        {
            Marshal.FreeHGlobal(infoPtr);
        }
    }

    private sealed class LockedTextBuffer
    {
        private readonly object _lock = new();
        private readonly StringBuilder _builder = new();

        public void Append(char[] buffer, int count)
        {
            lock (_lock)
            {
                _builder.Append(buffer, 0, count);
            }
        }

        public string GetText()
        {
            lock (_lock)
            {
                return _builder.ToString();
            }
        }
    }

    private static Task ReadTextChunksAsync(FileStream stream, LockedTextBuffer target)
    {
        return Task.Run(() =>
        {
            using (stream)
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                var buffer = new char[4096];
                try
                {
                    int read;
                    while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        target.Append(buffer, read);
                    }
                }
                catch
                {
                    // Expected if pipe is torn down after timeout/cancel.
                }
            }
        });
    }

    private static Task DrainStreamAsync(FileStream stream)
    {
        return Task.Run(() =>
        {
            using (stream)
            {
                var buffer = new byte[4096];
                try
                {
                    while (stream.Read(buffer, 0, buffer.Length) > 0)
                    {
                    }
                }
                catch
                {
                    // Expected when ConPTY closes.
                }
            }
        });
    }

    private static async Task<bool> WaitForProcessExitAsync(IntPtr hProcess, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var waitHandle = new ProcessWaitHandle(hProcess);
        using var unregisteredEvent = new ManualResetEvent(false);
        RegisteredWaitHandle? regWait = null;
        CancellationTokenRegistration ctr = default;

        try
        {
            regWait = ThreadPool.RegisterWaitForSingleObject(
                waitHandle,
                static (state, timedOut) =>
                {
                    if (!timedOut && state is TaskCompletionSource<bool> target)
                    {
                        target.TrySetResult(true);
                    }
                },
                tcs,
                Timeout.Infinite,
                executeOnlyOnce: true);

            ctr = cancellationToken.Register(
                static state =>
                {
                    if (state is TaskCompletionSource<bool> target)
                    {
                        target.TrySetResult(false);
                    }
                },
                tcs);

            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            ctr.Dispose();
            if (regWait is not null && regWait.Unregister(unregisteredEvent))
            {
                unregisteredEvent.WaitOne(TimeSpan.FromSeconds(1));
            }
        }
    }

    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(IntPtr processHandle)
        {
            SafeWaitHandle = new SafeWaitHandle(processHandle, ownsHandle: false);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COORD
    {
        public short X;
        public short Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(
        out SafeFileHandle hReadPipe,
        out SafeFileHandle hWritePipe,
        ref SECURITY_ATTRIBUTES lpPipeAttributes,
        int nSize);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(
        SafeFileHandle hObject,
        uint dwMask,
        uint dwFlags);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(
        COORD size,
        SafeFileHandle hInput,
        SafeFileHandle hOutput,
        uint dwFlags,
        out IntPtr phPC);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(
        IntPtr lpAttributeList,
        int dwAttributeCount,
        int dwFlags,
        ref IntPtr lpSize);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(
        IntPtr lpAttributeList,
        uint dwFlags,
        IntPtr attribute,
        IntPtr lpValue,
        IntPtr cbSize,
        IntPtr lpPreviousValue,
        IntPtr lpReturnSize);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        [In, Out] char[] lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
        uint dwCreationFlags,
        IntPtr lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFOEX lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        IntPtr hJob,
        int jobObjectInformationClass,
        IntPtr lpJobObjectInformation,
        uint cbJobObjectInformationLength);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr hThread);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
