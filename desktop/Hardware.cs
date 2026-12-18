using System;
using System.IO;
using System.Management;
using Microsoft.Win32;

namespace Halodive
{
    internal sealed class Hardware
    {
        public string Cpu;
        public string Gpu;
        public string Drive;
        public double RamGB;
        public double AvailableGB;
        public double VramGB;
        public double FreeGB;

        private const double BytesPerGb = 1073741824.0;

        public static Hardware Scan()
        {
            Hardware result = new Hardware();
            ReadCpuAndRam(result);
            ReadGraphics(result);
            ReadDisk(result);
            return result;
        }

        private static void ReadCpuAndRam(Hardware result)
        {
            try
            {
                using (ManagementObjectSearcher search = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor"))
                using (ManagementObjectCollection rows = search.Get())
                {
                    foreach (ManagementObject row in rows)
                    {
                        string name = Convert.ToString(row["Name"]);
                        if (!String.IsNullOrEmpty(name))
                        {
                            result.Cpu = name.Trim();
                            break;
                        }
                    }
                }
            }
            catch { }

            try
            {
                using (ManagementObjectSearcher search = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                using (ManagementObjectCollection rows = search.Get())
                {
                    foreach (ManagementObject row in rows)
                    {
                        ulong bytes;
                        if (UInt64.TryParse(Convert.ToString(row["TotalPhysicalMemory"]), out bytes))
                            result.RamGB = Math.Round(bytes / BytesPerGb, 1);
                        break;
                    }
                }
            }
            catch { }

            try
            {
                using (var search = new ManagementObjectSearcher("SELECT FreePhysicalMemory FROM Win32_OperatingSystem"))
                using (var rows = search.Get())
                    foreach (ManagementObject row in rows)
                    {
                        result.AvailableGB = Math.Round(Convert.ToDouble(row["FreePhysicalMemory"]) / 1048576, 1);
                        break;
                    }
            }
            catch (ManagementException) { }
            if (String.IsNullOrEmpty(result.Cpu)) result.Cpu = "Unknown CPU";
        }

        private static void ReadGraphics(Hardware result)
        {
            try
            {
                using (ManagementObjectSearcher search = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                using (ManagementObjectCollection rows = search.Get())
                {
                    foreach (ManagementObject row in rows)
                    {
                        string name = Convert.ToString(row["Name"]);
                        if (!String.IsNullOrEmpty(name))
                        {
                            if (String.IsNullOrEmpty(result.Gpu) || IsDiscreteName(name))
                                result.Gpu = name.Trim();
                        }
                    }
                }
            }
            catch { }

            // The driver-reported qwMemorySize is a 64-bit dedicated-memory value.
            // Do not use Win32_VideoController.AdapterRAM: it can describe shared
            // memory and is limited to 32 bits on many systems.
            ulong largest = 0;
            try
            {
                using (RegistryKey video = Registry.LocalMachine.OpenSubKey("SYSTEM\\CurrentControlSet\\Control\\Video"))
                {
                    if (video != null)
                    {
                        foreach (string guid in video.GetSubKeyNames())
                        {
                            using (RegistryKey adapter = video.OpenSubKey(guid + "\\0000"))
                            {
                                if (adapter == null) continue;
                                object raw = adapter.GetValue("HardwareInformation.qwMemorySize");
                                ulong bytes = ReadUInt64(raw);
                                string desc = Convert.ToString(adapter.GetValue("DriverDesc"));
                                if (bytes > largest && bytes < 16UL * 1024UL * 1024UL * 1024UL &&
                                    IsDiscreteName(desc) && NamesMatch(result.Gpu, desc))
                                {
                                    largest = bytes;
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // Only expose dedicated VRAM when the driver key matches a recognized
            // discrete adapter. Integrated GPUs can report reserved/shared memory here.
            if (largest > 0)
                result.VramGB = Math.Round(largest / BytesPerGb, 1);
            if (String.IsNullOrEmpty(result.Gpu)) result.Gpu = "Unknown GPU";
        }

        private static bool IsDiscreteName(string name)
        {
            if (String.IsNullOrEmpty(name)) return false;
            string value = name.ToUpperInvariant();
            return value.Contains("GEFORCE") || value.Contains("QUADRO") || value.Contains("RTX") || value.Contains("GTX") ||
                value.Contains("RADEON RX") || value.Contains("RADEON PRO") || value.Contains("FIREPRO") ||
                value.Contains("INTEL(R) ARC") || value.Contains("INTEL ARC");
        }

        private static bool NamesMatch(string left, string right)
        {
            if (String.IsNullOrEmpty(left) || String.IsNullOrEmpty(right)) return false;
            return left.IndexOf(right, StringComparison.OrdinalIgnoreCase) >= 0 ||
                right.IndexOf(left, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static ulong ReadUInt64(object value)
        {
            if (value is ulong) return (ulong)value;
            if (value is long) return (ulong)(long)value;
            byte[] bytes = value as byte[];
            if (bytes == null || (bytes.Length != 8 && bytes.Length != 4)) return 0;
            if (bytes.Length == 4) return BitConverter.ToUInt32(bytes, 0);
            return BitConverter.ToUInt64(bytes, 0);
        }

        private static void ReadDisk(Hardware result)
        {
            string models = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
            if (String.IsNullOrEmpty(models))
                models = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models");
            result.Drive = "the model drive";
            try
            {
                string path = Path.GetFullPath(models);
                string probe = path;
                while (!Directory.Exists(probe))
                {
                    DirectoryInfo parent = Directory.GetParent(probe);
                    if (parent == null) break;
                    probe = parent.FullName;
                }
                string root = Path.GetPathRoot(probe);
                if (!String.IsNullOrEmpty(root))
                {
                    DriveInfo drive = new DriveInfo(root);
                    result.Drive = drive.Name;
                    if (drive.IsReady)
                    {
                        result.FreeGB = Math.Round(drive.AvailableFreeSpace / BytesPerGb, 1);
                    }
                }
            }
            catch { }
        }
    }
}
