// <copyright file="NativeWrapper.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ProcessMemoryUtilities.Native
{
    using System;
    using System.Runtime.InteropServices;

    [Flags]
    public enum ProcessAccessFlags : uint
    {
        Read = 0x0010,
        VirtualMemoryRead = 0x0010,
        All = 0x001F0FFF
    }

    /// <summary>
    /// Linux implementation of memory reading using process_vm_readv.
    /// </summary>
    public static class NativeWrapper
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Iovec
        {
            public IntPtr Base;
            public IntPtr Length;
        }

        [DllImport("libc", EntryPoint = "process_vm_readv", SetLastError = true)]
        private static extern IntPtr process_vm_readv(
            int pid,
            in Iovec local_iov,
            ulong liovcnt,
            in Iovec remote_iov,
            ulong riovcnt,
            ulong flags);

        public static int LastError { get; set; } = 0;
        public static bool HasError => LastError != 0;

        public static IntPtr OpenProcess(ProcessAccessFlags processAccess, int processId)
        {
            // On Linux, the "handle" is simply the PID!
            LastError = 0;
            return new IntPtr(processId);
        }

        public static bool CloseHandle(IntPtr handle)
        {
            LastError = 0;
            return true;
        }

        public static unsafe bool ReadProcessMemory<T>(IntPtr handle, IntPtr processAddress, ref T value)
            where T : unmanaged
        {
            int pid = handle.ToInt32();
            int size = sizeof(T);
            fixed (T* ptr = &value)
            {
                var local = new Iovec { Base = (IntPtr)ptr, Length = (IntPtr)size };
                var remote = new Iovec { Base = processAddress, Length = (IntPtr)size };
                var nread = process_vm_readv(pid, in local, 1, in remote, 1, 0);
                if (nread.ToInt64() == size)
                {
                    LastError = 0;
                    return true;
                }
                LastError = Marshal.GetLastPInvokeError();
                return false;
            }
        }

        public static unsafe bool ReadProcessMemoryArray<T>(IntPtr handle, IntPtr processAddress, T[] buffer, out int numBytesRead)
            where T : unmanaged
        {
            int pid = handle.ToInt32();
            int elementSize = sizeof(T);
            int totalBytes = buffer.Length * elementSize;
            fixed (T* ptr = buffer)
            {
                var local = new Iovec { Base = (IntPtr)ptr, Length = (IntPtr)totalBytes };
                var remote = new Iovec { Base = processAddress, Length = (IntPtr)totalBytes };
                var nread = process_vm_readv(pid, in local, 1, in remote, 1, 0);
                long bytes = nread.ToInt64();
                if (bytes >= 0)
                {
                    numBytesRead = (int)bytes;
                    LastError = 0;
                    return bytes == totalBytes;
                }
                numBytesRead = 0;
                LastError = Marshal.GetLastPInvokeError();
                return false;
            }
        }
    }
}

namespace ProcessMemoryUtilities.Managed
{
    using System;
    using ProcessMemoryUtilities.Native;

    public static class NativeWrapper
    {
        public static IntPtr OpenProcess(ProcessAccessFlags processAccess, int processId) =>
            ProcessMemoryUtilities.Native.NativeWrapper.OpenProcess(processAccess, processId);

        public static bool CloseHandle(IntPtr handle) =>
            ProcessMemoryUtilities.Native.NativeWrapper.CloseHandle(handle);

        public static bool ReadProcessMemory<T>(IntPtr handle, IntPtr processAddress, ref T value)
            where T : unmanaged =>
            ProcessMemoryUtilities.Native.NativeWrapper.ReadProcessMemory(handle, processAddress, ref value);

        public static bool ReadProcessMemoryArray<T>(IntPtr handle, IntPtr processAddress, T[] buffer)
            where T : unmanaged =>
            ProcessMemoryUtilities.Native.NativeWrapper.ReadProcessMemoryArray(handle, processAddress, buffer, out _);
    }
}
