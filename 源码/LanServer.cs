using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

namespace LanDrop
{
    // 一个实例对应一次共享。只在指定网卡监听，停止后旧凭证和未结束的连接一并作废。
    internal sealed class LanServer : IDisposable
    {
        static readonly byte[] Home = Resource("phone.html"), Pair = Resource("pair.html");
        readonly TransferState state;
        readonly TcpListener listener;
        readonly object gate = new object();
        readonly Dictionary<TcpClient, SharedFile> clients = new Dictionary<TcpClient, SharedFile>();
        readonly List<KeyValuePair<IPAddress,DateTime>> failures = new List<KeyValuePair<IPAddress,DateTime>>();
        readonly string host, prefix = "/s/" + TransferState.Token() + "/";
        volatile bool closed;
        long lastSeen;
        long reserved;
        public readonly Adapter Network;
        public readonly string Code = NewCode();
        public string BaseUrl { get { return "http://" + host; } }
        public string Url { get { return BaseUrl + prefix; } }
        public bool RecentlyOnline { get { return DateTime.UtcNow.Ticks - Interlocked.Read(ref lastSeen) < 12 * TimeSpan.TicksPerSecond; } }
        public bool Closed { get { return closed; } }

        static byte[] Resource(string name)
        {
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (var output = new MemoryStream())
            {
                source.CopyTo(output);
                return output.ToArray();
            }
        }

        static string NewCode()
        {
            byte[] bytes = new byte[4];
            using (var rng = RandomNumberGenerator.Create())
            {
                uint value;
                do { rng.GetBytes(bytes); value = BitConverter.ToUInt32(bytes, 0); }
                while (value >= 4294000000u);
                return (value % 1000000).ToString("D6", CultureInfo.InvariantCulture);
            }
        }

        public LanServer(Adapter network, TransferState state)
        {
            Network = network;
            this.state = state;
            foreach (int port in new[] { 8787, 8788, 8789, 0 })
            {
                listener = new TcpListener(network.Address, port);
                listener.ExclusiveAddressUse = true;
                try { listener.Start(24); break; }
                catch (SocketException) { listener.Stop(); if (port == 0) throw; }
            }
            host = listener.LocalEndpoint.ToString();
            new Thread(Accept) { IsBackground = true, Name = "局域网快传" }.Start();
        }

        void Accept()
        {
            try
            {
                while (!closed)
                {
                    TcpClient c = null;
                    IPAddress peer;
                    try
                    {
                        c = listener.AcceptTcpClient();
                        var remote = c.Client.RemoteEndPoint as IPEndPoint;
                        if (remote == null) { c.Close(); continue; }
                        peer = remote.Address;
                    }
                    catch (SocketException e)
                    {
                        if (c != null) c.Close();
                        if (e.SocketErrorCode == SocketError.ConnectionReset ||
                            e.SocketErrorCode == SocketError.ConnectionAborted || e.SocketErrorCode == SocketError.NotConnected)
                            continue;
                        throw;
                    }
                    lock (gate)
                    {
                        if (closed || clients.Count >= 16 || !Network.Allows(peer))
                        {
                            c.Close();
                            continue;
                        }
                        clients.Add(c, null);
                    }
                    ThreadPool.QueueUserWorkItem(Serve, c);
                }
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
            finally { if (!closed) Dispose(); }
        }

        void Serve(object arg)
        {
            var client = (TcpClient)arg;
            try
            {
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 45000;
                var request = new Http(client);
                if (!request.ReadRequest()) { request.Error(400, "请求格式有误"); return; }
                client.ReceiveTimeout = 45000;
                Route(request, client);
                // Windows 在未读完请求正文时直接 Close 会发 RST，浏览器收不到错误提示。
                client.Client.Shutdown(SocketShutdown.Send);
                if (request.Method == "POST" && request.Length > 0)
                {
                    client.ReceiveTimeout = 250;
                    var tail = new byte[8192];
                    for (int i = 0; i < 16 && client.Client.Receive(tail) > 0; ++i) { }
                }
            }
            catch (Exception) { /* 对端断开或服务已停止，文件操作的清理由各自的 finally 完成。 */ }
            finally
            {
                client.Close();
                lock (gate) { clients.Remove(client); Monitor.PulseAll(gate); }
            }
        }

        void Route(Http req, TcpClient client)
        {
            var origin = req.Header("Origin");
            if (req.Header("Host") != host || (origin != null && origin != BaseUrl))
            { req.Error(403, "请从电脑显示的地址访问"); return; }
            bool get = req.Method == "GET" || req.Method == "HEAD";
            if (get && req.Path == "/") { req.Reply(200, "text/html; charset=utf-8", Pair); return; }
            if (req.Method == "POST" && req.Path == "/pair")
            {
                PairDevice(req, ((IPEndPoint)client.Client.RemoteEndPoint).Address);
                return;
            }
            if (!req.Path.StartsWith(prefix, StringComparison.Ordinal))
            {
                // 旧书签只能回到配对页，旧页面的轮询请求仍接收 JSON 失效提示。
                if (get && req.Path.Length == prefix.Length && req.Path.StartsWith("/s/", StringComparison.Ordinal)
                    && req.Path.EndsWith("/", StringComparison.Ordinal))
                    req.Reply(404, "text/html; charset=utf-8", Pair);
                else req.Error(404, "链接无效，请重新扫码或配对");
                return;
            }
            Interlocked.Exchange(ref lastSeen, DateTime.UtcNow.Ticks);
            string path = req.Path.Substring(prefix.Length);
            if (get && path == "") { req.Reply(200, "text/html; charset=utf-8", Home); return; }
            if (get && path == "list")
            {
                req.Json(200, new { folder = state.FolderLabel,
                    files = state.Files.Select(f => new { id = f.Id, name = f.Name, size = f.Size }).ToArray() });
                return;
            }
            if (get && path.StartsWith("download/", StringComparison.Ordinal))
            { Download(req, client, path.Substring(9)); return; }
            if (req.Method == "POST" && path == "upload") { Upload(req); return; }
            req.Error(404, "找不到此内容");
        }

        // 滚动一分钟内，同一地址最多五次错误，整个会话最多十五次。扫码直连不受输码限制。
        void PairDevice(Http req, IPAddress ip)
        {
            string value = req.Header("X-Pair-Code");
            DateTime now = DateTime.UtcNow;
            int wait = 0;
            lock (gate)
            {
                failures.RemoveAll(f => (now - f.Value).TotalSeconds >= 60);
                var local = failures.Where(f => ip.Equals(f.Key)).ToArray();
                if (failures.Count >= 15 || local.Length >= 5)
                {
                    var first = local.Length >= 5 ? local[0].Value : failures[0].Value;
                    wait = Math.Max(1, (int)Math.Ceiling(60 - (now - first).TotalSeconds));
                }
                else if (value != Code) failures.Add(new KeyValuePair<IPAddress,DateTime>(ip, now));
            }
            if (wait > 0)
                req.Json(429, new { error = "尝试次数过多，请稍后再试", retryAfter = wait });
            else if (value != Code)
                req.Json(403, new { error = "配对码不正确，请核对电脑上的六位数字", retryAfter = 0 });
            else req.Json(200, new { url = prefix });
        }

        void Download(Http req, TcpClient client, string id)
        {
            SharedFile file;
            lock (gate)
            {
                file = state.Find(id);
                if (file != null && !closed) clients[client] = file;
            }
            if (file == null || closed) { req.Error(404, "文件已移除"); return; }
            var job = req.Method == "HEAD" ? null : state.Begin(file.Name, file.Size, file);
            try
            {
                using (var input = file.Open())
                {
                    // 限制本机预写到套接字的量，避免慢速下载开始时进度提前跳过数 MB。
                    client.SendBufferSize = 256 * 1024;
                    string name = Uri.EscapeDataString(file.Name).Replace("'", "%27").Replace("*", "%2A");
                    req.Start(200, "application/octet-stream", file.Size,
                        "Content-Disposition: attachment; filename=\"download\"; filename*=UTF-8''" + name + "\r\n");
                    if (job == null) return;
                    req.Send(input, job);
                    job.Result = "已发送";
                }
            }
            catch (Exception)
            {
                if (job != null) job.Fail(req.Sent ? "发送中断" : "文件不可用，请重新添加");
                req.Error(409, "原文件已更改或无法读取，请在电脑上重新添加");
            }
        }

        void Upload(Http req)
        {
            string name = TransferState.SafeName(req.Header("X-File-Name"));
            if (name == null || req.Header("Content-Type") != "application/octet-stream")
            { req.Error(400, "请重新选择文件，检查文件名"); return; }
            if (req.Length < 0) { req.Error(411, "浏览器未提供文件大小"); return; }
            bool held = false;
            string temp = null;
            var job = state.Begin(name, req.Length, null);
            try
            {
                Directory.CreateDirectory(state.Folder);
                var drive = new DriveInfo(Path.GetPathRoot(state.Folder));
                lock (gate)
                {
                    if (req.Length <= drive.AvailableFreeSpace - reserved - (128L << 20))
                    {
                        reserved += req.Length;
                        held = true;
                    }
                }
                if (!held)
                {
                    job.Fail("电脑空间不足");
                    req.Error(507, "电脑可用空间不足，请清理后重试");
                    return;
                }
                var path = Path.Combine(state.Folder, "." + TransferState.Token() + ".part");
                using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                                    131072, FileOptions.SequentialScan))
                {
                    temp = path;
                    req.Receive(output, job);
                    output.Flush(true);
                }
                job.Name = state.Commit(temp, name, gate, delegate { return closed; });
                temp = null;
                job.Result = "已保存";
            }
            catch (Exception)
            {
                job.Fail(closed || Interlocked.Read(ref job.Done) < req.Length ? "接收中断" : "保存失败");
                req.Error(500, "电脑未能保存，请检查连接、文件名和可用空间");
                return;
            }
            finally
            {
                if (held) lock (gate) reserved -= req.Length;
                if (temp != null) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            req.Json(200, new { name = job.Name, size = job.Size });
        }

        public void Remove(SharedFile file)
        {
            lock (gate)
            {
                state.Remove(file);
                foreach (var item in clients) if (item.Value == file) item.Key.Close();
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (closed) return;
                closed = true;
                listener.Stop();
                foreach (var c in clients.Keys) c.Close();
                var until = DateTime.UtcNow.AddSeconds(3);
                while (clients.Count != 0 && DateTime.UtcNow < until) Monitor.Wait(gate, 50);
            }
        }
    }
}
