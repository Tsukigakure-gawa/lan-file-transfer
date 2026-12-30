using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Web.Script.Serialization;

namespace LanDrop
{
    // 每个连接只处理一条请求。只接受普通的定长 HTTP 消息，保留与头部一起读到的正文。
    internal sealed class Http
    {
        readonly NetworkStream stream;
        readonly byte[] buffer = new byte[16384];
        int offset, count;
        readonly Dictionary<string,string> headers = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        public string Method, Path;
        public long Length = -1;
        public bool Sent;

        public Http(TcpClient client) { stream = client.GetStream(); }
        public string Header(string key)
        {
            string value;
            return headers.TryGetValue(key, out value) ? value : null;
        }

        public bool ReadRequest()
        {
            while (offset < 4 || buffer[offset - 4] != 13 || buffer[offset - 3] != 10 ||
                   buffer[offset - 2] != 13 || buffer[offset - 1] != 10)
            {
                if (offset == count)
                {
                    if (count == buffer.Length) return false;
                    int n = stream.Read(buffer, count, buffer.Length - count);
                    if (n == 0) return false;
                    count += n;
                }
                ++offset;
            }
            string[] lines = Encoding.ASCII.GetString(buffer, 0, offset - 4).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] top = lines[0].Split(' ');
            if (top.Length != 3 || (top[2] != "HTTP/1.1" && top[2] != "HTTP/1.0")) return false;
            Method = top[0]; Path = top[1];
            for (int i = 1; i < lines.Length; ++i)
            {
                string line = lines[i];
                int colon = line.IndexOf(':');
                if (colon <= 0 || line.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0) return false;
                string key = line.Substring(0, colon);
                if (key.Trim() != key || headers.ContainsKey(key)) return false;
                headers.Add(key, line.Substring(colon + 1).Trim());
            }
            if (Header("Transfer-Encoding") != null || Header("Content-Encoding") != null) return false;
            if (Header("Content-Length") != null &&
                !Int64.TryParse(Header("Content-Length"), NumberStyles.None, CultureInfo.InvariantCulture, out Length)) return false;
            return true;
        }

        public void Receive(Stream file, Transfer status)
        {
            if (String.Equals(Header("Expect"), "100-continue", StringComparison.OrdinalIgnoreCase))
                WriteAscii("HTTP/1.1 100 Continue\r\n\r\n");
            int ready = (int)Math.Min(Length, count - offset);
            file.Write(buffer, offset, ready);
            long done = ready;
            System.Threading.Interlocked.Exchange(ref status.Done, done);
            byte[] block = new byte[131072];
            while (done < Length)
            {
                int n = stream.Read(block, 0, (int)Math.Min(block.Length, Length - done));
                if (n == 0) throw new EndOfStreamException();
                file.Write(block, 0, n);
                done += n;
                System.Threading.Interlocked.Exchange(ref status.Done, done);
            }
        }
        public void Send(Stream file, Transfer status)
        {
            byte[] block = new byte[131072];
            long done = 0;
            while (done < status.Size)
            {
                int n = file.Read(block, 0, (int)Math.Min(block.Length, status.Size - done));
                if (n == 0) throw new EndOfStreamException();
                stream.Write(block, 0, n);
                done += n;
                System.Threading.Interlocked.Exchange(ref status.Done, done);
            }
        }

        void WriteAscii(string text)
        {
            byte[] data = Encoding.ASCII.GetBytes(text);
            stream.Write(data, 0, data.Length);
        }
        public void Start(int code, string type, long size, string extra)
        {
            if (Sent) throw new InvalidOperationException();
            Sent = true;
            WriteAscii("HTTP/1.1 " + code + (code == 200 ? " OK" : " Error") + "\r\n" +
                "Connection: close\r\nContent-Type: " + type + "\r\nContent-Length: " + size.ToString(CultureInfo.InvariantCulture) + "\r\n" +
                "Cache-Control: private, no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n" +
                "X-Frame-Options: DENY\r\nCross-Origin-Resource-Policy: same-origin\r\n" +
                "Content-Security-Policy: default-src 'none'; connect-src 'self'; img-src data:; " +
                "style-src 'unsafe-inline'; script-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\n" +
                extra + "\r\n");
        }
        public void Reply(int code, string type, byte[] data)
        {
            Start(code, type, data.Length, "");
            if (Method != "HEAD") stream.Write(data, 0, data.Length);
        }
        public void Json(int code, object data)
        {
            string json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue }.Serialize(data);
            Reply(code, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
        }
        public void Error(int code, string message)
        {
            if (!Sent) Json(code, new { error = message });
        }
    }
}
