namespace GameHelper.Utils
{
    using System;
    using System.IO;
    using System.Text.RegularExpressions;

    public static class LinuxProcessFinder
    {
        public static (int Pid, IntPtr BaseAddress, int ImageSize, string ExeName)? FindPoEProcess()
        {
            var rx = new Regex(@"PathOfExile.*\.exe", RegexOptions.IgnoreCase);
            var procDir = new DirectoryInfo("/proc");

            int bestPid = 0;
            string bestExe = "";
            IntPtr bestBase = IntPtr.Zero;

            foreach (var dir in procDir.GetDirectories())
            {
                if (!int.TryParse(dir.Name, out int pid) || pid == Environment.ProcessId)
                {
                    continue;
                }

                try
                {
                    string mapsPath = Path.Combine(dir.FullName, "maps");
                    if (!File.Exists(mapsPath)) continue;

                    IntPtr moduleBase = IntPtr.Zero;
                    string foundExe = "";
                    foreach (var line in File.ReadLines(mapsPath))
                    {
                        if (rx.IsMatch(line))
                        {
                            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            if (parts.Length < 6) continue;
                            string path = parts[parts.Length - 1].Trim();
                            string filename = Path.GetFileName(path);
                            if (rx.IsMatch(filename))
                            {
                                var range = parts[0].Split('-');
                                long start = Convert.ToInt64(range[0], 16);
                                if (moduleBase == IntPtr.Zero || start < moduleBase.ToInt64())
                                {
                                    moduleBase = new IntPtr(start);
                                    foundExe = filename;
                                }
                            }
                        }
                    }

                    if (moduleBase != IntPtr.Zero && pid > bestPid)
                    {
                        bestPid = pid;
                        bestExe = foundExe;
                        bestBase = moduleBase;
                    }
                }
                catch
                {
                    // Ignore access errors on some /proc entries
                }
            }

            if (bestPid > 0 && bestBase != IntPtr.Zero)
            {
                // Read image size from PE header
                int size = 0x5000000; // default 80MB fallback
                try
                {
                    using var reader = new SafeMemoryHandle(bestPid);
                    int e_lfanew = reader.ReadMemory<int>(bestBase + 0x3C);
                    if (e_lfanew > 0 && e_lfanew < 0x1000)
                    {
                        int sizeOfImage = reader.ReadMemory<int>(bestBase + e_lfanew + 0x50);
                        if (sizeOfImage > 0)
                        {
                            size = sizeOfImage;
                        }
                    }
                }
                catch { }

                return (bestPid, bestBase, size, bestExe);
            }

            return null;
        }
    }
}
