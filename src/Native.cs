using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;

namespace DRBypass
{
    internal struct ProcInfo
    {
        public int Pid;
        public int ParentPid;
        public string Name;
    }

    internal static class Native
    {
        private const uint TH32CS_SNAPPROCESS = 0x00000002;
        private static readonly IntPtr InvalidHandle = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        /// <summary>Tum sureclerin PID, ust PID ve exe adini ucuz bir sekilde listeler.</summary>
        public static List<ProcInfo> Snapshot()
        {
            var list = new List<ProcInfo>(512);
            IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snap == InvalidHandle || snap == IntPtr.Zero) return list;
            try
            {
                var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
                if (!Process32FirstW(snap, ref e)) return list;
                do
                {
                    list.Add(new ProcInfo { Pid = (int)e.th32ProcessID, ParentPid = (int)e.th32ParentProcessID, Name = e.szExeFile });
                } while (Process32NextW(snap, ref e));
            }
            finally
            {
                CloseHandle(snap);
            }
            return list;
        }

        /// <summary>WMI ile surecin exe yolunu ve komut satirini okur. Bulunamazsa null.</summary>
        public static Tuple<string, string> GetPathAndCommandLine(int pid)
        {
            try
            {
                using (var s = new ManagementObjectSearcher(
                    $"SELECT ExecutablePath, CommandLine FROM Win32_Process WHERE ProcessId = {pid}"))
                using (var results = s.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo)
                            return Tuple.Create(mo["ExecutablePath"] as string ?? "", mo["CommandLine"] as string ?? "");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"WMI pid {pid}: {ex.Message}");
            }
            return null;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOW
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcessW(string lpApplicationName, System.Text.StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags,
            IntPtr lpEnvironment, string lpCurrentDirectory, ref STARTUPINFOW lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

        private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

        /// <summary>
        /// Sureci tutamac mirasi OLMADAN baslatir. Process.Start(UseShellExecute=false) bizim
        /// soketlerimizi alt surece miras birakir; o zaman port ve baglantilar asili kalir.
        /// Doner: PID, basarisizsa 0.
        /// </summary>
        public static int StartProcess(string exe, string args, string workDir, IDictionary<string, string> envOverrides)
        {
            var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
                env[(string)e.Key] = (string)e.Value;
            foreach (var kv in envOverrides) env[kv.Key] = kv.Value;

            var block = new System.Text.StringBuilder();
            foreach (var kv in env) block.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
            block.Append('\0');

            IntPtr envPtr = Marshal.StringToHGlobalUni(block.ToString());
            try
            {
                var si = new STARTUPINFOW { cb = Marshal.SizeOf(typeof(STARTUPINFOW)) };
                var cmd = new System.Text.StringBuilder($"\"{exe}\" {args}".TrimEnd());
                if (!CreateProcessW(exe, cmd, IntPtr.Zero, IntPtr.Zero, false, CREATE_UNICODE_ENVIRONMENT,
                        envPtr, workDir, ref si, out var pi))
                {
                    Log.Error($"CreateProcess basarisiz ({Marshal.GetLastWin32Error()}): {exe}");
                    return 0;
                }
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                return pi.dwProcessId;
            }
            finally
            {
                Marshal.FreeHGlobal(envPtr);
            }
        }

        /// <summary>Komut satirindan exe yolunu atar, kalan argumanlari doner.</summary>
        public static string StripExe(string commandLine)
        {
            if (string.IsNullOrEmpty(commandLine)) return "";
            string c = commandLine.TrimStart();
            int end;
            if (c.StartsWith("\""))
            {
                end = c.IndexOf('"', 1);
                end = end < 0 ? c.Length : end + 1;
            }
            else
            {
                end = c.IndexOf(' ');
                if (end < 0) end = c.Length;
            }
            return c.Substring(end).Trim();
        }
    }
}
