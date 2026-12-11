using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SimpleVirtualDrive
{
    public class MountedIsoInfo
    {
        public string DriveLetter { get; set; }
        public string VolumeLabel { get; set; }
        public string IsoPath { get; set; }
        public string PhysicalPath { get; set; }
    }

    public static class IsoMounter
    {
        private const uint VIRTUAL_STORAGE_TYPE_DEVICE_ISO = 1;
        private static readonly Guid VIRTUAL_STORAGE_TYPE_VENDOR_MICROSOFT =
            new Guid("EC984AEC-A0F9-47e9-901F-71415A66345B");

        private const uint VIRTUAL_DISK_ACCESS_ATTACH_RO = 0x00010000;
        private const uint VIRTUAL_DISK_ACCESS_DETACH = 0x00040000;
        private const uint VIRTUAL_DISK_ACCESS_GET_INFO = 0x00080000;

        private const uint OPEN_VIRTUAL_DISK_FLAG_NONE = 0x00000000;
        private const uint ATTACH_VIRTUAL_DISK_FLAG_READ_ONLY = 0x00000001;
        private const uint ATTACH_VIRTUAL_DISK_FLAG_PERMANENT_LIFETIME = 0x00000004;
        private const uint DETACH_VIRTUAL_DISK_FLAG_NONE = 0x00000000;

        private const int OPEN_VIRTUAL_DISK_VERSION_1 = 1;
        private const int ATTACH_VIRTUAL_DISK_VERSION_1 = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct VIRTUAL_STORAGE_TYPE
        {
            public uint DeviceId;
            public Guid VendorId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct OPEN_VIRTUAL_DISK_PARAMETERS
        {
            public int Version;
            public uint RWDepth;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ATTACH_VIRTUAL_DISK_PARAMETERS
        {
            public int Version;
            public uint Reserved;
        }

        [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
        private static extern uint OpenVirtualDisk(
            ref VIRTUAL_STORAGE_TYPE VirtualStorageType,
            string Path,
            uint VirtualDiskAccessMask,
            uint Flags,
            ref OPEN_VIRTUAL_DISK_PARAMETERS Parameters,
            out IntPtr Handle);

        [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
        private static extern uint AttachVirtualDisk(
            IntPtr VirtualDiskHandle,
            IntPtr SecurityDescriptor,
            uint Flags,
            uint ProviderSpecificFlags,
            ref ATTACH_VIRTUAL_DISK_PARAMETERS Parameters,
            IntPtr Overlapped);

        [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
        private static extern uint DetachVirtualDisk(
            IntPtr VirtualDiskHandle,
            uint Flags,
            uint ProviderSpecificFlags);

        [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetVirtualDiskPhysicalPath(
            IntPtr VirtualDiskHandle,
            ref uint DiskPathSizeInBytes,
            StringBuilder DiskPath);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint QueryDosDevice(
            string lpDeviceName,
            StringBuilder lpTargetPath,
            uint ucchMax);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            IntPtr hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            IntPtr lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        /// <summary>
        /// 按盘符弹出光驱（用于兜底卸载非本软件记录路径的已挂载 ISO）。
        /// </summary>
        public static void EjectDrive(string driveLetter)
        {
            if (string.IsNullOrEmpty(driveLetter))
            {
                return;
            }

            string normalized = driveLetter.TrimEnd('\\');
            if (!normalized.EndsWith(":", StringComparison.Ordinal))
            {
                normalized += ":";
            }

            string devicePath = @"\\.\" + normalized;
            IntPtr handle = CreateFile(
                devicePath,
                GENERIC_READ,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle == INVALID_HANDLE_VALUE || handle == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                throw new Win32Exception(err, string.Format("无法打开光驱 {0} (错误码 {1})", normalized, err));
            }

            try
            {
                uint bytesReturned;
                bool ok = DeviceIoControl(
                    handle,
                    IOCTL_STORAGE_EJECT_MEDIA,
                    IntPtr.Zero,
                    0,
                    IntPtr.Zero,
                    0,
                    out bytesReturned,
                    IntPtr.Zero);

                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new Win32Exception(err, string.Format("弹出光驱 {0} 失败 (错误码 {1})", normalized, err));
                }
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        /// <summary>
        /// 挂载指定 ISO 文件并返回挂载信息（包含分配的盘符）。
        /// </summary>
        public static MountedIsoInfo MountIso(string isoPath)
        {
            if (string.IsNullOrEmpty(isoPath) || !File.Exists(isoPath))
            {
                throw new FileNotFoundException("找不到指定的 ISO 文件。", isoPath);
            }

            string fullPath = Path.GetFullPath(isoPath);
            IntPtr handle = IntPtr.Zero;

            try
            {
                handle = OpenIsoHandle(fullPath,
                    VIRTUAL_DISK_ACCESS_ATTACH_RO | VIRTUAL_DISK_ACCESS_GET_INFO | VIRTUAL_DISK_ACCESS_DETACH);

                // 如果已经挂载，GetVirtualDiskPhysicalPath 会直接成功
                string existingPhysical = TryGetPhysicalPath(handle);
                if (string.IsNullOrEmpty(existingPhysical))
                {
                    ATTACH_VIRTUAL_DISK_PARAMETERS attachParams = new ATTACH_VIRTUAL_DISK_PARAMETERS();
                    attachParams.Version = ATTACH_VIRTUAL_DISK_VERSION_1;

                    uint attachRes = AttachVirtualDisk(
                        handle,
                        IntPtr.Zero,
                        ATTACH_VIRTUAL_DISK_FLAG_READ_ONLY | ATTACH_VIRTUAL_DISK_FLAG_PERMANENT_LIFETIME,
                        0,
                        ref attachParams,
                        IntPtr.Zero);

                    // 0 = ERROR_SUCCESS, 183 = ERROR_ALREADY_EXISTS
                    if (attachRes != 0 && attachRes != 183)
                    {
                        throw new Win32Exception((int)attachRes,
                            string.Format("挂载 ISO 失败 (错误码 {0}): {1}", attachRes, new Win32Exception((int)attachRes).Message));
                    }
                }

                string physicalPath = TryGetPhysicalPath(handle);
                string driveLetter = WaitForDriveLetter(physicalPath, 3000);
                string label = GetDriveLabel(driveLetter);

                return new MountedIsoInfo
                {
                    IsoPath = fullPath,
                    PhysicalPath = physicalPath,
                    DriveLetter = driveLetter,
                    VolumeLabel = label
                };
            }
            finally
            {
                if (handle != IntPtr.Zero)
                {
                    CloseHandle(handle);
                }
            }
        }

        /// <summary>
        /// 卸载指定 ISO 文件。
        /// </summary>
        public static void DismountIso(string isoPath)
        {
            if (string.IsNullOrEmpty(isoPath))
            {
                return;
            }

            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = OpenIsoHandle(isoPath, VIRTUAL_DISK_ACCESS_DETACH);
                uint res = DetachVirtualDisk(handle, DETACH_VIRTUAL_DISK_FLAG_NONE, 0);
                // 0 = ERROR_SUCCESS, 21 = ERROR_NOT_READY (already detached), 1168 = ERROR_NOT_FOUND
                if (res != 0 && res != 21 && res != 1168)
                {
                    throw new Win32Exception((int)res,
                        string.Format("卸载 ISO 失败 (错误码 {0}): {1}", res, new Win32Exception((int)res).Message));
                }
            }
            finally
            {
                if (handle != IntPtr.Zero)
                {
                    CloseHandle(handle);
                }
            }
        }

        /// <summary>
        /// 检查某个 ISO 文件当前是否处于挂载状态，若是则返回挂载信息，否则返回 null。
        /// </summary>
        public static MountedIsoInfo GetMountStatus(string isoPath)
        {
            if (string.IsNullOrEmpty(isoPath) || !File.Exists(isoPath))
            {
                return null;
            }

            IntPtr handle = IntPtr.Zero;
            try
            {
                handle = OpenIsoHandle(isoPath, VIRTUAL_DISK_ACCESS_GET_INFO);
                string physicalPath = TryGetPhysicalPath(handle);
                if (string.IsNullOrEmpty(physicalPath))
                {
                    return null;
                }

                string driveLetter = FindDriveLetterByPhysicalPath(physicalPath);
                if (string.IsNullOrEmpty(driveLetter))
                {
                    return null;
                }

                return new MountedIsoInfo
                {
                    IsoPath = Path.GetFullPath(isoPath),
                    PhysicalPath = physicalPath,
                    DriveLetter = driveLetter,
                    VolumeLabel = GetDriveLabel(driveLetter)
                };
            }
            catch
            {
                return null;
            }
            finally
            {
                if (handle != IntPtr.Zero)
                {
                    CloseHandle(handle);
                }
            }
        }

        /// <summary>
        /// 列出当前系统中所有已就绪的光驱盘符（包括外部右键挂载的 ISO）。
        /// </summary>
        public static List<MountedIsoInfo> GetAllMountedCdDrives(IEnumerable<string> knownIsoPaths)
        {
            Dictionary<string, MountedIsoInfo> byDrive = new Dictionary<string, MountedIsoInfo>(StringComparer.OrdinalIgnoreCase);

            // 先检查已知的 ISO 路径（可以精准关联 ISO 路径）
            if (knownIsoPaths != null)
            {
                foreach (string path in knownIsoPaths)
                {
                    MountedIsoInfo info = GetMountStatus(path);
                    if (info != null && !string.IsNullOrEmpty(info.DriveLetter))
                    {
                        byDrive[info.DriveLetter] = info;
                    }
                }
            }

            // 再补充扫描系统中所有已就绪的 CD-ROM 盘符
            DriveInfo[] drives = DriveInfo.GetDrives();
            foreach (DriveInfo d in drives)
            {
                if (d.DriveType == DriveType.CDRom)
                {
                    string letter = d.Name.TrimEnd('\\');
                    if (!byDrive.ContainsKey(letter))
                    {
                        bool ready = false;
                        string label = string.Empty;
                        try
                        {
                            ready = d.IsReady;
                            if (ready)
                            {
                                label = d.VolumeLabel;
                            }
                        }
                        catch
                        {
                            ready = false;
                        }

                        if (ready)
                        {
                            byDrive[letter] = new MountedIsoInfo
                            {
                                DriveLetter = letter,
                                VolumeLabel = label,
                                IsoPath = "(系统已挂载镜像 / 物理光驱)",
                                PhysicalPath = GetDosDeviceTarget(letter)
                            };
                        }
                    }
                }
            }

            List<MountedIsoInfo> result = new List<MountedIsoInfo>(byDrive.Values);
            result.Sort(delegate(MountedIsoInfo a, MountedIsoInfo b)
            {
                return string.Compare(a.DriveLetter, b.DriveLetter, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        private static IntPtr OpenIsoHandle(string isoPath, uint accessMask)
        {
            VIRTUAL_STORAGE_TYPE storageType = new VIRTUAL_STORAGE_TYPE();
            storageType.DeviceId = VIRTUAL_STORAGE_TYPE_DEVICE_ISO;
            storageType.VendorId = VIRTUAL_STORAGE_TYPE_VENDOR_MICROSOFT;

            OPEN_VIRTUAL_DISK_PARAMETERS openParams = new OPEN_VIRTUAL_DISK_PARAMETERS();
            openParams.Version = OPEN_VIRTUAL_DISK_VERSION_1;

            IntPtr handle;
            uint res = OpenVirtualDisk(
                ref storageType,
                isoPath,
                accessMask,
                OPEN_VIRTUAL_DISK_FLAG_NONE,
                ref openParams,
                out handle);

            if (res != 0)
            {
                throw new Win32Exception((int)res,
                    string.Format("打开 ISO 镜像失败 (错误码 {0}): {1}", res, new Win32Exception((int)res).Message));
            }

            return handle;
        }

        private static string TryGetPhysicalPath(IntPtr handle)
        {
            uint size = 512;
            StringBuilder sb = new StringBuilder((int)(size / 2));
            uint res = GetVirtualDiskPhysicalPath(handle, ref size, sb);
            if (res == 0)
            {
                return sb.ToString();
            }
            return null;
        }

        private static string WaitForDriveLetter(string physicalPath, int timeoutMs)
        {
            int elapsed = 0;
            const int step = 100;
            while (elapsed < timeoutMs)
            {
                string drive = FindDriveLetterByPhysicalPath(physicalPath);
                if (!string.IsNullOrEmpty(drive))
                {
                    return drive;
                }
                Thread.Sleep(step);
                elapsed += step;
            }
            return string.Empty;
        }

        private static string FindDriveLetterByPhysicalPath(string physicalPath)
        {
            if (string.IsNullOrEmpty(physicalPath))
            {
                return string.Empty;
            }

            // physicalPath 形如 "\\.\CDROM1"，先查询它的 NT 设备路径（如 "\Device\CdRom1"）
            string deviceName = physicalPath;
            if (deviceName.StartsWith(@"\\.\", StringComparison.Ordinal))
            {
                deviceName = deviceName.Substring(4);
            }

            string targetNtPath = GetDosDeviceTarget(deviceName);
            if (string.IsNullOrEmpty(targetNtPath))
            {
                return string.Empty;
            }

            DriveInfo[] drives = DriveInfo.GetDrives();
            foreach (DriveInfo d in drives)
            {
                if (d.DriveType == DriveType.CDRom)
                {
                    string letter = d.Name.TrimEnd('\\'); // e.g. "E:"
                    string driveTarget = GetDosDeviceTarget(letter);
                    if (string.Equals(driveTarget, targetNtPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return letter;
                    }
                }
            }

            return string.Empty;
        }

        private static string GetDosDeviceTarget(string dosDeviceName)
        {
            StringBuilder sb = new StringBuilder(512);
            uint count = QueryDosDevice(dosDeviceName, sb, (uint)sb.Capacity);
            if (count == 0)
            {
                return string.Empty;
            }
            string raw = sb.ToString();
            int nullIndex = raw.IndexOf('\0');
            return nullIndex >= 0 ? raw.Substring(0, nullIndex) : raw;
        }

        private static string GetDriveLabel(string driveLetter)
        {
            if (string.IsNullOrEmpty(driveLetter))
            {
                return string.Empty;
            }
            try
            {
                DriveInfo info = new DriveInfo(driveLetter);
                if (info.IsReady)
                {
                    return info.VolumeLabel;
                }
            }
            catch
            {
            }
            return string.Empty;
        }
    }
}
