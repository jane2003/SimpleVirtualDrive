using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;

namespace SimpleVirtualDrive
{
    public class IsoSourceItem
    {
        public string FullPath { get; set; }
        public string Name { get; set; }
        public bool IsDirectory { get; set; }
        public long SizeBytes { get; set; }
    }

    public static class IsoCreator
    {
        // 最大限制 4GB（ISO 9660 + Joliet 通用刻录标准安全上限）
        public const long MaxTotalSizeBytes = 4L * 1024L * 1024L * 1024L;
        public const long MaxSingleFileBytes = 4L * 1024L * 1024L * 1024L - 1L;

        private const int FsiFileSystemISO9660 = 1;
        private const int FsiFileSystemJoliet = 2;

        private const uint STGM_READ = 0x00000000;
        private const uint STGM_SHARE_DENY_WRITE = 0x00000020;

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateStreamOnFileEx(
            string pszFile,
            uint grfMode,
            uint dwAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool fCreate,
            IStream pstmTemplate,
            out IStream ppstm);

        /// <summary>
        /// 计算文件或文件夹的总大小（字节），同时检查是否有单个文件超过 4GB。
        /// </summary>
        public static long CalculateSize(string path, out string oversizedFile)
        {
            oversizedFile = null;
            if (File.Exists(path))
            {
                FileInfo fi = new FileInfo(path);
                if (fi.Length > MaxSingleFileBytes)
                {
                    oversizedFile = fi.FullName;
                }
                return fi.Length;
            }

            if (Directory.Exists(path))
            {
                long total = 0;
                Stack<string> dirs = new Stack<string>();
                dirs.Push(path);

                while (dirs.Count > 0)
                {
                    string current = dirs.Pop();
                    string[] files = Directory.GetFiles(current);
                    foreach (string f in files)
                    {
                        FileInfo fi = new FileInfo(f);
                        if (fi.Length > MaxSingleFileBytes && oversizedFile == null)
                        {
                            oversizedFile = fi.FullName;
                        }
                        total += fi.Length;
                    }

                    string[] subDirs = Directory.GetDirectories(current);
                    foreach (string sd in subDirs)
                    {
                        dirs.Push(sd);
                    }
                }
                return total;
            }

            return 0;
        }

        /// <summary>
        /// 将指定文件与文件夹列表打包生成标准的 ISO 9660 + Joliet 镜像（刻录软件通用识别）。
        /// </summary>
        public static void CreateIso(
            IList<IsoSourceItem> items,
            string volumeLabel,
            string outputIsoPath,
            Action<int, string> onProgress,
            CancellationToken cancellationToken)
        {
            if (items == null || items.Count == 0)
            {
                throw new InvalidOperationException("请先添加至少一个文件或文件夹。");
            }

            long totalSourceBytes = 0;
            foreach (IsoSourceItem item in items)
            {
                if (item.IsDirectory)
                {
                    if (!Directory.Exists(item.FullPath))
                    {
                        throw new DirectoryNotFoundException("找不到文件夹：" + item.FullPath);
                    }
                }
                else
                {
                    if (!File.Exists(item.FullPath))
                    {
                        throw new FileNotFoundException("找不到文件：" + item.FullPath, item.FullPath);
                    }
                }

                string oversized;
                long itemSize = CalculateSize(item.FullPath, out oversized);
                if (oversized != null)
                {
                    throw new InvalidOperationException("单个文件超过 4GB 上限（ISO 9660 标准限制）：\n" + oversized);
                }
                totalSourceBytes += itemSize;
            }

            if (totalSourceBytes > MaxTotalSizeBytes)
            {
                throw new InvalidOperationException(
                    string.Format("所选内容总大小为 {0}，超过 4.00 GB 上限。", FormatSize(totalSourceBytes)));
            }

            string cleanLabel = SanitizeVolumeLabel(volumeLabel);

            Type fsiType = Type.GetTypeFromProgID("IMAPI2FS.MsftFileSystemImage");
            if (fsiType == null)
            {
                throw new NotSupportedException("当前系统未找到 IMAPIv2 组件（IMAPI2FS.MsftFileSystemImage）。");
            }

            object fsiObj = null;
            object resultObj = null;
            IStream imageStream = null;
            List<IStream> openedFileStreams = new List<IStream>();

            try
            {
                ReportProgress(onProgress, 0, "正在初始化光盘文件系统 (ISO 9660 + Joliet)...");
                fsiObj = Activator.CreateInstance(fsiType);
                dynamic fsi = fsiObj;

                fsi.FileSystemsToCreate = FsiFileSystemISO9660 | FsiFileSystemJoliet;
                fsi.VolumeName = cleanLabel;
                // 0 表示不受 700MB CD 扇区上限约束，按实际文件大小分配扇区
                fsi.FreeMediaBlocks = 0;

                dynamic root = fsi.Root;

                for (int i = 0; i < items.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    IsoSourceItem item = items[i];
                    ReportProgress(onProgress, 0, string.Format("正在索引 ({0}/{1}): {2}", i + 1, items.Count, item.Name));

                    if (item.IsDirectory)
                    {
                        // includeBaseDirectory = true，在光盘根目录保留该文件夹名称
                        root.AddTree(item.FullPath, true);
                    }
                    else
                    {
                        IStream fileStream;
                        SHCreateStreamOnFileEx(
                            item.FullPath,
                            STGM_READ | STGM_SHARE_DENY_WRITE,
                            0,
                            false,
                            null,
                            out fileStream);
                        openedFileStreams.Add(fileStream);
                        root.AddFile(item.Name, fileStream);
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                ReportProgress(onProgress, 2, "正在生成光盘镜像结构...");

                resultObj = fsi.CreateResultImage();
                dynamic result = resultObj;

                long totalBlocks = Convert.ToInt64(result.TotalBlocks);
                long blockSize = Convert.ToInt64(result.BlockSize);
                long totalIsoBytes = totalBlocks * blockSize;

                imageStream = (IStream)result.ImageStream;

                string outDir = Path.GetDirectoryName(outputIsoPath);
                if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
                {
                    Directory.CreateDirectory(outDir);
                }

                const int bufferSize = 1024 * 1024; // 1MB 分块写入
                byte[] buffer = new byte[bufferSize];
                long writtenBytes = 0;
                int lastPercent = -1;

                IntPtr bytesReadPtr = Marshal.AllocHGlobal(sizeof(int));
                try
                {
                    using (FileStream fs = new FileStream(outputIsoPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize))
                    {
                        while (true)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            imageStream.Read(buffer, buffer.Length, bytesReadPtr);
                            int bytesRead = Marshal.ReadInt32(bytesReadPtr);
                            if (bytesRead <= 0)
                            {
                                break;
                            }

                            fs.Write(buffer, 0, bytesRead);
                            writtenBytes += bytesRead;

                            if (totalIsoBytes > 0)
                            {
                                int percent = (int)Math.Min(100, (writtenBytes * 100L) / totalIsoBytes);
                                if (percent != lastPercent)
                                {
                                    lastPercent = percent;
                                    ReportProgress(onProgress, percent,
                                        string.Format("正在写入 ISO... {0}% ({1} / {2})",
                                            percent, FormatSize(writtenBytes), FormatSize(totalIsoBytes)));
                                }
                            }
                        }
                        fs.Flush();
                    }
                }
                catch
                {
                    TryDeleteFile(outputIsoPath);
                    throw;
                }
                finally
                {
                    Marshal.FreeHGlobal(bytesReadPtr);
                }

                ReportProgress(onProgress, 100, "ISO 生成完成！");
            }
            finally
            {
                if (imageStream != null)
                {
                    Marshal.FinalReleaseComObject(imageStream);
                }
                if (resultObj != null)
                {
                    Marshal.FinalReleaseComObject(resultObj);
                }
                foreach (IStream s in openedFileStreams)
                {
                    if (s != null)
                    {
                        Marshal.FinalReleaseComObject(s);
                    }
                }
                if (fsiObj != null)
                {
                    Marshal.FinalReleaseComObject(fsiObj);
                }
            }
        }

        public static string SanitizeVolumeLabel(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "NEW_DISC";
            }

            string trimmed = raw.Trim();
            char[] invalidChars = new char[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|', ';' };
            foreach (char c in invalidChars)
            {
                trimmed = trimmed.Replace(c.ToString(), "_");
            }

            // Joliet 卷标标准上限为 16 个字符
            if (trimmed.Length > 16)
            {
                trimmed = trimmed.Substring(0, 16);
            }

            return string.IsNullOrWhiteSpace(trimmed) ? "NEW_DISC" : trimmed;
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024L)
            {
                return bytes + " B";
            }
            if (bytes < 1024L * 1024L)
            {
                return string.Format("{0:F1} KB", bytes / 1024.0);
            }
            if (bytes < 1024L * 1024L * 1024L)
            {
                return string.Format("{0:F2} MB", bytes / (1024.0 * 1024.0));
            }
            return string.Format("{0:F2} GB", bytes / (1024.0 * 1024.0 * 1024.0));
        }

        private static void ReportProgress(Action<int, string> onProgress, int percent, string status)
        {
            if (onProgress != null)
            {
                onProgress(percent, status);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }
    }
}
