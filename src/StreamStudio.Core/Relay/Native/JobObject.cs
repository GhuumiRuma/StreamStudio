using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace StreamStudio.Core.Relay.Native;

internal sealed partial class JobObject : IDisposable
{
    private readonly SafeFileHandle? _handle;

    public JobObject()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        _handle = CreateJobObjectW(IntPtr.Zero, null);
        if (_handle.IsInvalid)
        {
            return;
        }

        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE },
        };
        var length = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(length);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            SetInformationJobObject(_handle, JobObjectInfoType.ExtendedLimitInformation, ptr, (uint)length);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    public void Assign(Process process) => TryAssign(process);

    /// <summary>Adds the process to the job; false when it couldn't be (it already ended, or Windows refused).</summary>
    public bool TryAssign(Process process)
    {
        if (_handle is null || _handle.IsInvalid)
        {
            return false;
        }

        try
        {
            return !process.HasExited && AssignProcessToJobObject(_handle, process.Handle);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>How many processes in the job are still running (0 when the job couldn't be created).</summary>
    public int ActiveProcessCount => TryGetAccounting(out var info) ? (int)info.ActiveProcesses : 0;

    /// <summary>
    /// The processor time every process in the job has used while in it, including ones that already ended (zero when
    /// the job couldn't be created).
    /// </summary>
    public TimeSpan TotalCpuTime => TryGetAccounting(out var info) ? TimeSpan.FromTicks(info.TotalUserTime + info.TotalKernelTime) : TimeSpan.Zero;

    private bool TryGetAccounting(out JOBOBJECT_BASIC_ACCOUNTING_INFORMATION info)
    {
        info = default;
        if (_handle is null || _handle.IsInvalid || _handle.IsClosed)
        {
            return false;
        }

        var length = Marshal.SizeOf<JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>();
        var ptr = Marshal.AllocHGlobal(length);
        try
        {
            if (!QueryInformationJobObject(_handle, JobObjectInfoType.BasicAccountingInformation, ptr, (uint)length, IntPtr.Zero))
            {
                return false;
            }

            info = Marshal.PtrToStructure<JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(ptr);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    /// <summary>The ids of the processes in the job right now (including ones its members started).</summary>
    public IReadOnlyList<int> ProcessIds
    {
        get
        {
            if (_handle is null || _handle.IsInvalid || _handle.IsClosed)
            {
                return [];
            }

            for (var capacity = 64; capacity <= 4096; capacity *= 4)
            {
                // JOBOBJECT_BASIC_PROCESS_ID_LIST: two DWORD counts, then ULONG_PTR ids (which start at offset 8).
                const int header = 8;
                var length = header + (capacity * IntPtr.Size);
                var ptr = Marshal.AllocHGlobal(length);
                try
                {
                    if (!QueryInformationJobObject(_handle, JobObjectInfoType.BasicProcessIdList, ptr, (uint)length, IntPtr.Zero))
                    {
                        if (Marshal.GetLastPInvokeError() == ErrorMoreData)
                        {
                            continue;
                        }

                        return [];
                    }

                    var assigned = Marshal.ReadInt32(ptr);
                    var listed = Marshal.ReadInt32(ptr, 4);
                    if (listed < assigned && capacity < 4096)
                    {
                        continue;
                    }

                    var ids = new List<int>(listed);
                    for (var i = 0; i < listed; i++)
                    {
                        ids.Add((int)Marshal.ReadIntPtr(ptr, header + (i * IntPtr.Size)).ToInt64());
                    }

                    return ids;
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                }
            }

            return [];
        }
    }

    /// <summary>Ends every process in the job at once (they get no chance to save; used only as a last resort).</summary>
    public bool TerminateAll(uint exitCode = 1) =>
        _handle is not null && !_handle.IsInvalid && !_handle.IsClosed && TerminateJobObject(_handle, exitCode);

    public void Dispose() => _handle?.Dispose();

    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
    private const int ErrorMoreData = 234;

    private enum JobObjectInfoType
    {
        BasicAccountingInformation = 1,
        BasicProcessIdList = 3,
        ExtendedLimitInformation = 9,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_ACCOUNTING_INFORMATION
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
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
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(SafeFileHandle hJob, JobObjectInfoType jobObjectInfoClass, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeFileHandle hJob, IntPtr hProcess);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(SafeFileHandle hJob, JobObjectInfoType jobObjectInformationClass, IntPtr lpJobObjectInformation, uint cbJobObjectInformationLength, IntPtr lpReturnLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(SafeFileHandle hJob, uint uExitCode);
}

