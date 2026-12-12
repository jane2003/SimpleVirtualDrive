using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace SimpleVirtualDrive
{
    public enum AudioCdImageFormat
    {
        WavAndCue = 0,
        BinAndCue = 1
    }

    public class AudioTrackItem
    {
        public string FilePath { get; set; }
        public string Title { get; set; }
        public string Performer { get; set; }
        public double DurationSeconds { get; set; }
        public bool IsNativeCdWav { get; set; }
        public string FormatInfo { get; set; }
    }

    public static class AudioCdCreator
    {
        // CD-DA 红皮书标准：44100 Hz, 16-bit, 双声道, 每秒 75 帧, 每帧 2352 字节
        public const int SampleRate = 44100;
        public const int BitsPerSample = 16;
        public const int Channels = 2;
        public const int FramesPerSecond = 75;
        public const int BytesPerFrame = 2352;
        public const int BytesPerSecond = SampleRate * (BitsPerSample / 8) * Channels; // 176400
        public const double MaxStandardCdSeconds = 80.0 * 60.0; // 80 分钟标准 CD-R

        private static readonly string[] SupportedExtensions = new string[]
        {
            ".wav", ".flac", ".dsf", ".dff", ".mp3", ".m4a", ".aac", ".ogg", ".wma", ".ape", ".alac", ".aiff", ".aif", ".opus", ".wv"
        };

        public static bool IsDsdAudioFile(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            string ext = Path.GetExtension(path);
            return string.Equals(ext, ".dsf", StringComparison.OrdinalIgnoreCase)
                || string.Equals(ext, ".dff", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSupportedAudioFile(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }
            string ext = Path.GetExtension(path);
            foreach (string s in SupportedExtensions)
            {
                if (string.Equals(ext, s, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 查找 ffmpeg.exe（优先软件同目录，其次系统 PATH）。
        /// </summary>
        public static string FindFfmpegPath()
        {
            string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe");
            if (File.Exists(localPath))
            {
                return localPath;
            }

            string envPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] dirs = envPath.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string dir in dirs)
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                }
            }
            return null;
        }

        /// <summary>
        /// 读取音频文件的基本信息（时长、是否为标准 CD 规格 WAV）。
        /// </summary>
        public static AudioTrackItem InspectTrack(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                throw new FileNotFoundException("找不到音频文件。", filePath);
            }

            string ext = Path.GetExtension(filePath);
            string title = Path.GetFileNameWithoutExtension(filePath);

            long dataOffset;
            long dataLength;
            int sampleRate;
            int bitsPerSample;
            int channels;

            if (string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase) &&
                TryParseWavHeader(filePath, out dataOffset, out dataLength, out sampleRate, out bitsPerSample, out channels))
            {
                double duration = 0;
                int byteRate = sampleRate * (bitsPerSample / 8) * channels;
                if (byteRate > 0)
                {
                    duration = (double)dataLength / byteRate;
                }

                bool isNativeCd = (sampleRate == SampleRate && bitsPerSample == BitsPerSample && channels == Channels);
                return new AudioTrackItem
                {
                    FilePath = Path.GetFullPath(filePath),
                    Title = title,
                    Performer = string.Empty,
                    DurationSeconds = duration,
                    IsNativeCdWav = isNativeCd,
                    FormatInfo = isNativeCd
                        ? "WAV (CD无损直通)"
                        : string.Format("WAV ({0}Hz/{1}bit/{2}ch，需自动重采样)", sampleRate, bitsPerSample, channels)
                };
            }

            // 非标准 WAV：尝试用 ffmpeg 读取时长
            string ffmpeg = FindFfmpegPath();
            if (string.IsNullOrEmpty(ffmpeg))
            {
                throw new InvalidOperationException(
                    string.Format("文件 \"{0}\" 不是标准 CD 规格 WAV（44.1kHz/16bit/双声道），且未检测到 ffmpeg.exe，无法自动转换。",
                        Path.GetFileName(filePath)));
            }

            double probedDuration = ProbeDurationWithFfmpeg(ffmpeg, filePath);
            bool isDsd = IsDsdAudioFile(filePath);
            return new AudioTrackItem
            {
                FilePath = Path.GetFullPath(filePath),
                Title = title,
                Performer = string.Empty,
                DurationSeconds = probedDuration,
                IsNativeCdWav = false,
                FormatInfo = isDsd
                    ? ext.TrimStart('.').ToUpperInvariant() + " (DSD→CD高保真重采样)"
                    : ext.TrimStart('.').ToUpperInvariant() + " (自动转CD无损)"
            };
        }

        /// <summary>
        /// 将曲目列表打包生成标准音乐 CD 镜像（整轨 WAV+CUE 或 BIN+CUE），供 EAC / ImgBurn 直接刻录。
        /// </summary>
        public static void CreateAudioCdImage(
            IList<AudioTrackItem> tracks,
            string albumTitle,
            string albumPerformer,
            int pregapSeconds,
            AudioCdImageFormat format,
            string outputCuePath,
            Action<int, string> onProgress,
            CancellationToken cancellationToken)
        {
            if (tracks == null || tracks.Count == 0)
            {
                throw new InvalidOperationException("请先添加至少一首音乐文件。");
            }
            if (tracks.Count > 99)
            {
                throw new InvalidOperationException("标准音乐 CD 最多支持 99 首音轨。");
            }

            string outDir = Path.GetDirectoryName(outputCuePath);
            if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir))
            {
                Directory.CreateDirectory(outDir);
            }

            string baseName = Path.GetFileNameWithoutExtension(outputCuePath);
            string audioExt = (format == AudioCdImageFormat.WavAndCue) ? ".wav" : ".bin";
            string audioFileName = baseName + audioExt;
            string outputAudioPath = Path.Combine(outDir ?? string.Empty, audioFileName);

            string ffmpegPath = null;
            foreach (AudioTrackItem t in tracks)
            {
                if (!t.IsNativeCdWav)
                {
                    ffmpegPath = FindFfmpegPath();
                    if (string.IsNullOrEmpty(ffmpegPath))
                    {
                        throw new InvalidOperationException("包含非标准 CD 规格的音频文件，但未找到 ffmpeg.exe。");
                    }
                    break;
                }
            }

            StringBuilder cue = new StringBuilder();
            cue.AppendLine("REM COMMENT \"Created by SimpleVirtualDrive\"");
            if (!string.IsNullOrWhiteSpace(albumPerformer))
            {
                cue.AppendLine(string.Format("PERFORMER \"{0}\"", EscapeCueText(albumPerformer)));
            }
            if (!string.IsNullOrWhiteSpace(albumTitle))
            {
                cue.AppendLine(string.Format("TITLE \"{0}\"", EscapeCueText(albumTitle)));
            }
            cue.AppendLine(string.Format("FILE \"{0}\" {1}",
                audioFileName,
                format == AudioCdImageFormat.WavAndCue ? "WAVE" : "BINARY"));

            long currentFrame = 0;
            long totalPcmBytesWritten = 0;
            byte[] pregapSilence = (pregapSeconds > 0)
                ? new byte[pregapSeconds * FramesPerSecond * BytesPerFrame]
                : null;

            try
            {
                using (FileStream outFs = new FileStream(outputAudioPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024))
                {
                    // 如果是整轨 WAV 格式，先预留 44 字节 WAV 头部，写完后再回填总长度
                    if (format == AudioCdImageFormat.WavAndCue)
                    {
                        outFs.Write(new byte[44], 0, 44);
                    }

                    for (int i = 0; i < tracks.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        AudioTrackItem track = tracks[i];

                        int basePercent = (i * 95) / tracks.Count;
                        ReportProgress(onProgress, basePercent,
                            string.Format("正在处理音轨 {0}/{1}：{2}", i + 1, tracks.Count, track.Title));

                        cue.AppendLine(string.Format("  TRACK {0:D2} AUDIO", i + 1));
                        cue.AppendLine(string.Format("    TITLE \"{0}\"", EscapeCueText(
                            string.IsNullOrWhiteSpace(track.Title) ? ("Track " + (i + 1)) : track.Title)));

                        string trackPerformer = !string.IsNullOrWhiteSpace(track.Performer)
                            ? track.Performer
                            : albumPerformer;
                        if (!string.IsNullOrWhiteSpace(trackPerformer))
                        {
                            cue.AppendLine(string.Format("    PERFORMER \"{0}\"", EscapeCueText(trackPerformer)));
                        }

                        // 第 2 首及之后的曲目如果设置了曲间停顿，写入静音帧并标记 INDEX 00 / INDEX 01
                        if (i > 0 && pregapSeconds > 0 && pregapSilence != null)
                        {
                            cue.AppendLine(string.Format("    INDEX 00 {0}", FramesToMsf(currentFrame)));
                            outFs.Write(pregapSilence, 0, pregapSilence.Length);
                            totalPcmBytesWritten += pregapSilence.Length;
                            currentFrame += pregapSeconds * FramesPerSecond;
                        }

                        cue.AppendLine(string.Format("    INDEX 01 {0}", FramesToMsf(currentFrame)));

                        long trackBytes = WriteTrackPcmAligned(track, ffmpegPath, outFs, cancellationToken);
                        totalPcmBytesWritten += trackBytes;
                        currentFrame += trackBytes / BytesPerFrame;
                    }

                    if (format == AudioCdImageFormat.WavAndCue)
                    {
                        if (totalPcmBytesWritten > uint.MaxValue - 36)
                        {
                            throw new InvalidOperationException("总音频数据超过 WAV 格式 4GB 上限。");
                        }
                        outFs.Seek(0, SeekOrigin.Begin);
                        WriteWavHeader(outFs, (uint)totalPcmBytesWritten);
                    }

                    outFs.Flush();
                }

                ReportProgress(onProgress, 98, "正在写入 CUE 音轨表...");
                // EAC 在 Windows 下按系统 ANSI 编码（简体中文即 GBK）解析 CUE，使用 UTF-8 会导致中文乱码并吞掉引号
                File.WriteAllText(outputCuePath, cue.ToString(), Encoding.Default);

                ReportProgress(onProgress, 100, "音乐 CD 镜像生成完成！");
            }
            catch
            {
                TryDelete(outputAudioPath);
                TryDelete(outputCuePath);
                throw;
            }
        }

        private static long WriteTrackPcmAligned(
            AudioTrackItem track,
            string ffmpegPath,
            FileStream outFs,
            CancellationToken cancellationToken)
        {
            long written = 0;

            if (track.IsNativeCdWav)
            {
                long dataOffset;
                long dataLength;
                int sr, bits, ch;
                if (!TryParseWavHeader(track.FilePath, out dataOffset, out dataLength, out sr, out bits, out ch))
                {
                    throw new InvalidDataException("无法解析 WAV 文件：" + track.FilePath);
                }

                byte[] buffer = new byte[256 * 1024];
                using (FileStream inFs = new FileStream(track.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    inFs.Seek(dataOffset, SeekOrigin.Begin);
                    long remaining = dataLength;
                    while (remaining > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int toRead = (int)Math.Min(buffer.Length, remaining);
                        int read = inFs.Read(buffer, 0, toRead);
                        if (read <= 0)
                        {
                            break;
                        }
                        outFs.Write(buffer, 0, read);
                        written += read;
                        remaining -= read;
                    }
                }
            }
            else
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = ffmpegPath;
                if (IsDsdAudioFile(track.FilePath))
                {
                    // DSD (DSF/DFF) 含大量 20kHz 以上超声量化噪声：先用二阶低通滤除超声噪声，再通过三角抖动高质量重采样到 CD-DA 44.1kHz/16-bit
                    psi.Arguments = string.Format(
                        "-hide_banner -loglevel error -i \"{0}\" -vn -af \"lowpass=f=22000:poles=2,aresample=44100:dither_method=triangular\" -f s16le -acodec pcm_s16le -ar 44100 -ac 2 pipe:1",
                        track.FilePath);
                }
                else
                {
                    psi.Arguments = string.Format(
                        "-hide_banner -loglevel error -i \"{0}\" -vn -f s16le -acodec pcm_s16le -ar 44100 -ac 2 pipe:1",
                        track.FilePath);
                }
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;

                using (Process proc = Process.Start(psi))
                {
                    StringBuilder errSb = new StringBuilder();
                    proc.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data != null)
                        {
                            errSb.AppendLine(e.Data);
                        }
                    };
                    proc.BeginErrorReadLine();

                    byte[] buffer = new byte[256 * 1024];
                    Stream stdout = proc.StandardOutput.BaseStream;
                    while (true)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            try { proc.Kill(); } catch { }
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        int read = stdout.Read(buffer, 0, buffer.Length);
                        if (read <= 0)
                        {
                            break;
                        }
                        outFs.Write(buffer, 0, read);
                        written += read;
                    }

                    proc.WaitForExit();
                    if (proc.ExitCode != 0)
                    {
                        throw new InvalidOperationException(
                            string.Format("转换音频 \"{0}\" 失败：\n{1}",
                                Path.GetFileName(track.FilePath), errSb.ToString().Trim()));
                    }
                }
            }

            // 严格按 CD-DA 扇区边界（2352 字节/帧）补零对齐
            long remainder = written % BytesPerFrame;
            if (remainder != 0)
            {
                int padLen = (int)(BytesPerFrame - remainder);
                byte[] pad = new byte[padLen];
                outFs.Write(pad, 0, padLen);
                written += padLen;
            }

            return written;
        }

        private static bool TryParseWavHeader(
            string filePath,
            out long dataOffset,
            out long dataLength,
            out int sampleRate,
            out int bitsPerSample,
            out int channels)
        {
            dataOffset = 0;
            dataLength = 0;
            sampleRate = 0;
            bitsPerSample = 0;
            channels = 0;

            try
            {
                using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (BinaryReader br = new BinaryReader(fs))
                {
                    if (fs.Length < 44)
                    {
                        return false;
                    }

                    string riff = Encoding.ASCII.GetString(br.ReadBytes(4));
                    br.ReadUInt32(); // file size
                    string wave = Encoding.ASCII.GetString(br.ReadBytes(4));
                    if (riff != "RIFF" || wave != "WAVE")
                    {
                        return false;
                    }

                    bool foundFmt = false;
                    bool foundData = false;
                    ushort audioFormat = 0;

                    while (fs.Position + 8 <= fs.Length)
                    {
                        string chunkId = Encoding.ASCII.GetString(br.ReadBytes(4));
                        uint chunkSize = br.ReadUInt32();
                        long chunkStart = fs.Position;

                        if (chunkId == "fmt ")
                        {
                            if (chunkSize < 16)
                            {
                                return false;
                            }
                            audioFormat = br.ReadUInt16();
                            channels = br.ReadUInt16();
                            sampleRate = (int)br.ReadUInt32();
                            br.ReadUInt32(); // byte rate
                            br.ReadUInt16(); // block align
                            bitsPerSample = br.ReadUInt16();
                            foundFmt = true;
                        }
                        else if (chunkId == "data")
                        {
                            dataOffset = chunkStart;
                            dataLength = Math.Min((long)chunkSize, fs.Length - chunkStart);
                            foundData = true;
                        }

                        if (foundFmt && foundData)
                        {
                            break;
                        }

                        long nextPos = chunkStart + chunkSize + (chunkSize % 2);
                        if (nextPos > fs.Length || nextPos < chunkStart)
                        {
                            break;
                        }
                        fs.Seek(nextPos, SeekOrigin.Begin);
                    }

                    // 1 = PCM
                    return foundFmt && foundData && audioFormat == 1;
                }
            }
            catch
            {
                return false;
            }
        }

        private static double ProbeDurationWithFfmpeg(string ffmpegPath, string filePath)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = ffmpegPath;
                psi.Arguments = string.Format("-hide_banner -i \"{0}\"", filePath);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardOutput = true;

                using (Process proc = Process.Start(psi))
                {
                    string stderr = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(5000);

                    // 解析 "Duration: HH:MM:SS.xx"
                    int idx = stderr.IndexOf("Duration:", StringComparison.OrdinalIgnoreCase);
                    if (idx >= 0)
                    {
                        string sub = stderr.Substring(idx + 9).Trim();
                        int comma = sub.IndexOf(',');
                        if (comma > 0)
                        {
                            sub = sub.Substring(0, comma).Trim();
                        }
                        TimeSpan ts;
                        if (TimeSpan.TryParse(sub, out ts))
                        {
                            return ts.TotalSeconds;
                        }
                    }
                }
            }
            catch
            {
            }
            return 0;
        }

        private static void WriteWavHeader(Stream stream, uint pcmDataBytes)
        {
            using (BinaryWriter bw = new BinaryWriter(stream, Encoding.ASCII, true))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write((uint)(36 + pcmDataBytes));
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write((uint)16);
                bw.Write((ushort)1); // PCM
                bw.Write((ushort)Channels);
                bw.Write((uint)SampleRate);
                bw.Write((uint)BytesPerSecond);
                bw.Write((ushort)(Channels * (BitsPerSample / 8)));
                bw.Write((ushort)BitsPerSample);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(pcmDataBytes);
            }
        }

        public static string FramesToMsf(long totalFrames)
        {
            long frames = totalFrames % FramesPerSecond;
            long totalSeconds = totalFrames / FramesPerSecond;
            long seconds = totalSeconds % 60;
            long minutes = totalSeconds / 60;
            return string.Format("{0:D2}:{1:D2}:{2:D2}", minutes, seconds, frames);
        }

        public static string FormatDuration(double seconds)
        {
            if (seconds < 0)
            {
                seconds = 0;
            }
            int total = (int)Math.Round(seconds);
            int mins = total / 60;
            int secs = total % 60;
            return string.Format("{0:D2}:{1:D2}", mins, secs);
        }

        private static string EscapeCueText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            return text.Replace("\"", "'").Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static void ReportProgress(Action<int, string> onProgress, int percent, string status)
        {
            if (onProgress != null)
            {
                onProgress(percent, status);
            }
        }

        private static void TryDelete(string path)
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
