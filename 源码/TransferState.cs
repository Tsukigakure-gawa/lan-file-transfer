using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace LanDrop
{
    internal sealed class Adapter
    {
        public readonly IPAddress Address, Mask;
        public readonly string Name;
        private int priority;

        public Adapter(IPAddress ip, IPAddress mask, string name)
        {
            Address = ip;
            Mask = mask;
            Name = name;
        }
        public override string ToString() { return Name + "  ·  " + Address; }

        static bool Private(IPAddress ip)
        {
            byte[] b = ip.GetAddressBytes();
            return b.Length == 4 && (b[0] == 10 ||
                (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                (b[0] == 192 && b[1] == 168));
        }

        public bool Allows(IPAddress remote)
        {
            if (IPAddress.IsLoopback(Address)) return remote.Equals(Address);
            if (!Private(remote) || !Private(Address)) return false;
            byte[] local = Address.GetAddressBytes(), other = remote.GetAddressBytes(), mask = Mask.GetAddressBytes();
            for (int i = 0; i < 4; ++i)
                if ((local[i] & mask[i]) != (other[i] & mask[i])) return false;
            return true;
        }

        public static Adapter[] Find()
        {
            var choices = new List<Adapter>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                try
                {
                    var p = nic.GetIPProperties();
                    int rank = p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork) ? 4 : 0;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) rank += 2;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet) rank++;
                    foreach (var item in p.UnicastAddresses)
                    {
                        if (Private(item.Address) && item.IPv4Mask != null && !item.IPv4Mask.Equals(IPAddress.Any))
                            choices.Add(new Adapter(item.Address, item.IPv4Mask, nic.Name) { priority = rank });
                    }
                }
                catch (NetworkInformationException) { }
            }
            return choices.OrderByDescending(a => a.priority).ToArray();
        }
    }

    internal sealed class SharedFile
    {
        public readonly string Id, Name, FullPath;
        public readonly long Size;
        readonly HandleInfo original;

        // 对应 Windows 的 BY_HANDLE_FILE_INFORMATION。只保存元数据，不持有原文件句柄。
        [StructLayout(LayoutKind.Sequential)]
        struct HandleInfo
        {
            public FileAttributes Attributes;
            public FILETIME Created, Accessed, Modified;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;

            public long Length { get { return ((long)SizeHigh << 32) | SizeLow; } }

            public bool Matches(HandleInfo other)
            {
                return Volume == other.Volume && IndexHigh == other.IndexHigh && IndexLow == other.IndexLow &&
                       Length == other.Length && Created.Equals(other.Created) && Modified.Equals(other.Modified);
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle file, out HandleInfo info);

        static HandleInfo Inspect(FileStream stream)
        {
            HandleInfo info;
            if (!GetFileInformationByHandle(stream.SafeFileHandle, out info))
                throw new IOException("读取文件信息失败", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            return info;
        }

        public SharedFile(string path)
        {
            var info = new FileInfo(path);
            CheckRegular(info);
            using (var f = info.Open(FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                original = Inspect(f);
                Size = original.Length;
            }
            Id = TransferState.Token();
            Name = info.Name;
            FullPath = info.FullName;
        }
        static void CheckRegular(FileInfo info)
        {
            if (info.FullName.StartsWith(@"\\") || info.FullName.IndexOf(':', 2) >= 0 || !info.Exists ||
                (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new IOException("请选择本机的普通文件");
        }
        public FileStream Open()
        {
            CheckRegular(new FileInfo(FullPath));
            var input = new FileStream(FullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                                       65536, FileOptions.SequentialScan);
            try
            {
                // 身份核对与实际发送使用同一个句柄，避免检查路径后文件被替换。
                if (!original.Matches(Inspect(input)))
                    throw new IOException("文件已更改，请重新添加");
                return input;
            }
            catch
            {
                input.Dispose();
                throw;
            }
        }
    }

    internal sealed class Transfer
    {
        public readonly SharedFile Source; // 接收时为 null
        public readonly long Size;
        public volatile string Name;
        public long Done;
        public volatile string Result;
        public volatile bool Failed;
        // 网络线程只递增 Done。以下样本由 UI 线程读取，使用单调计时避免系统校时影响速度。
        readonly Queue<KeyValuePair<long,long>> samples = new Queue<KeyValuePair<long,long>>();
        public string Rate { get; private set; }
        public Transfer(string name, long size, SharedFile source)
        {
            Source = source;
            Size = size;
            Name = name;
            samples.Enqueue(new KeyValuePair<long,long>(Stopwatch.GetTimestamp(), 0));
        }
        public void SampleRate()
        {
            long done = Interlocked.Read(ref Done);
            if (Result != null || done >= Size)
            {
                if (samples.Count > 0) samples.Clear();
                Rate = null;
                return;
            }
            long now = Stopwatch.GetTimestamp();
            // 以最近约两秒的字节增量平滑每次读写的波动，停滞时也定时采样。
            while (samples.Count > 1 && now - samples.Peek().Key > Stopwatch.Frequency * 2)
                samples.Dequeue();
            var start = samples.Peek();
            if (now - samples.Last().Key < Stopwatch.Frequency / 10) return;
            samples.Enqueue(new KeyValuePair<long,long>(now,done));
            double kib = (done - start.Value) / 1024.0 * Stopwatch.Frequency / (now - start.Key);
            Rate = kib >= 1024 ? (kib / 1024).ToString("0.##") + " MB/s" :
                kib > 0 && kib < 0.1 ? "<0.1 KB/s" : kib.ToString("0.#") + " KB/s";
        }
        public void Fail(string message)
        {
            Failed = true;
            Result = message;
        }
    }

    // 只有显式添加到 shared 的对象才可下载。接收历史与分享列表分开。
    internal sealed class TransferState
    {
        readonly object gate = new object();
        readonly List<SharedFile> shared = new List<SharedFile>();
        readonly List<Transfer> history = new List<Transfer>();
        public readonly string Folder, FolderLabel;

        public TransferState(string folder, string label)
        {
            Folder = Path.GetFullPath(folder);
            FolderLabel = label;
        }
        public static string Token()
        {
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }
        public bool Add(string path)
        {
            var file = new SharedFile(path);
            lock (gate)
            {
                if (shared.Any(s => s.FullPath == file.FullPath)) return false;
                shared.Insert(0, file);
                return true;
            }
        }
        public void Remove(SharedFile file) { lock (gate) shared.Remove(file); }
        public SharedFile[] Files { get { lock (gate) return shared.ToArray(); } }
        public SharedFile Find(string id) { lock (gate) return shared.Find(s => s.Id == id); }
        public Transfer[] History { get { lock (gate) return history.ToArray(); } }
        public Transfer Begin(string name, long size, SharedFile source)
        {
            var transfer = new Transfer(name, size, source);
            lock (gate)
            {
                history.Insert(0, transfer);
                if (history.Count > 300)
                {
                    int at = history.FindLastIndex(t => t.Result != null);
                    if (at >= 0) history.RemoveAt(at);
                }
            }
            return transfer;
        }

        public static string SafeName(string encoded)
        {
            if (String.IsNullOrWhiteSpace(encoded) || encoded.Length > 4096) return null;
            string name = Uri.UnescapeDataString(encoded).Trim().TrimEnd('.', ' ');
            if (name.Length == 0 || name.IndexOfAny(new[] {'\\', '/', ':', '\0'}) >= 0) return null;
            var invalid = Path.GetInvalidFileNameChars();
            var clean = new StringBuilder();
            foreach (char c in name)
                clean.Append(Array.IndexOf(invalid, c) >= 0 || (c >= '\u202a' && c <= '\u202e') ||
                    (c >= '\u2066' && c <= '\u2069') ? '_' : c);
            name = clean.ToString();
            string device = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (new[] { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "CLOCK$" }.Contains(device) ||
                (device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) &&
                "0123456789¹²³".Contains(device[3]))) name = "_" + name;
            // 避免资源管理器将接收的配置和快捷方式直接解释为系统内容。
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("autorun.inf", StringComparison.OrdinalIgnoreCase) ||
                new[] { ".lnk", ".url", ".scf", ".website", ".library-ms", ".search-ms" }
                  .Contains(Path.GetExtension(name).ToLowerInvariant())) name += ".download";
            return name;
        }

        // 临时文件和目标在同一目录，File.Move 不覆盖同名目标。
        public string Commit(string temp, string name, object sessionLock, Func<bool> stopped)
        {
            string ext = Path.GetExtension(name);
            string stem = name.Substring(0, name.Length - ext.Length);
            int budget = Math.Min(235, 255 - Folder.Length - 1);
            if (ext.Length > budget - 12) { stem = name; ext = ""; }
            for (int i = 0; i < 100000; ++i)
            {
                string suffix = i == 0 ? "" : " (" + i + ")";
                int take = Math.Min(stem.Length, budget - suffix.Length - ext.Length);
                if (take < 0) throw new PathTooLongException();
                if (take > 0 && Char.IsHighSurrogate(stem[take - 1])) take--;
                string result = stem.Substring(0, take).TrimEnd('.', ' ') + suffix + ext;
                string dest = Path.Combine(Folder, result);
                if (stopped()) throw new OperationCanceledException();
                if (File.Exists(dest) || Directory.Exists(dest)) continue;
                try
                {
                    lock (sessionLock)
                    {
                        if (stopped()) throw new OperationCanceledException();
                        File.Move(temp, dest);
                    }
                    return result;
                }
                catch (IOException)
                {
                    if (!File.Exists(dest) && !Directory.Exists(dest)) throw;
                }
            }
            throw new IOException("同名文件过多");
        }
    }
}
