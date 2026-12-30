using System;
using System.Drawing;
using System.Text;

namespace LanDrop
{
    // 固定使用 QR 版本 5、M 级纠错，字节模式最多 84 字节。
    // 两组数据各 43 字节，每组另有 24 字节 Reed-Solomon 校验码。
    internal static class Qr
    {
        const int Side = 37, Border = 4, Data = 43, Check = 24;

        public static Bitmap Make(string url, int maxPixels)
        {
            int modules = Side + 2 * Border;
            int scale = maxPixels / modules;
            if (scale < 1) throw new ArgumentOutOfRangeException("maxPixels");
            byte[] bytes = Encoding.UTF8.GetBytes(url);
            if (bytes.Length > 2 * Data - 2) throw new ArgumentException("二维码地址过长。", "url");
            bool[,] grid = Build(Encode(bytes));
            Bitmap result = new Bitmap(modules * scale, modules * scale);
            using (Graphics g = Graphics.FromImage(result))
            using (Brush ink = new SolidBrush(Color.FromArgb(18, 52, 53)))
            {
                g.Clear(Color.White);
                for (int y = 0; y < Side; ++y)
                for (int x = 0; x < Side; ++x)
                    if (grid[y, x])
                        g.FillRectangle(ink, (x + Border) * scale, (y + Border) * scale, scale, scale);
            }
            return result;
        }

        static byte[] Encode(byte[] message)
        {
            // 4 位模式指示符 + 8 位长度 + 消息 + 4 位结束符。
            byte[] payload = new byte[2 * Data];
            payload[0] = (byte)(0x40 | (message.Length >> 4));
            payload[1] = (byte)((message.Length & 15) << 4);
            for (int i = 0; i < message.Length; ++i)
            {
                payload[i + 1] |= (byte)(message[i] >> 4);
                payload[i + 2] = (byte)((message[i] & 15) << 4);
            }
            for (int i = message.Length + 2; i < payload.Length; ++i)
                payload[i] = (byte)((i - message.Length) % 2 == 0 ? 0xec : 0x11);

            // 构建生成多项式，各组分别除以它，取余数作为纠错码。
            byte[] generator = new byte[Check + 1];
            generator[0] = 1;
            byte root = 1;
            for (int i = 1; i <= Check; ++i)
            {
                for (int j = i; j > 0; --j) generator[j] ^= Multiply(root, generator[j - 1]);
                root = Multiply(root, 2);
            }
            byte[] stream = new byte[2 * (Data + Check)];
            for (int group = 0; group < 2; ++group)
            {
                byte[] block = new byte[Data + Check];
                Array.Copy(payload, group * Data, block, 0, Data);
                for (int i = 0; i < Data; ++i)
                {
                    stream[2 * i + group] = payload[group * Data + i];
                    for (int j = 1; j <= Check; ++j)
                        block[i + j] ^= Multiply(block[i], generator[j]);
                }
                for (int i = Data; i < block.Length; ++i) stream[2 * i + group] = block[i];
            }
            return stream;
        }

        static byte Multiply(int a, int b)
        {
            int product = 0;
            while (b != 0)
            {
                if ((b & 1) != 0) product ^= a;
                b >>= 1;
                a <<= 1;
                if (a >= 256) a ^= 0x11d;
            }
            return (byte)product;
        }

        static void Target(bool?[,] grid, int cx, int cy, int radius)
        {
            for (int y = Math.Max(cy - radius, 0); y <= Math.Min(cy + radius, Side - 1); ++y)
            for (int x = Math.Max(cx - radius, 0); x <= Math.Min(cx + radius, Side - 1); ++x)
            {
                int ring = Math.Max(Math.Abs(cx - x), Math.Abs(cy - y));
                grid[y, x] = radius == 4 ? ring <= 1 || ring == 3 : ring != 1;
            }
        }

        static void WriteFormat(bool?[,] grid, int mask)
        {
            // M 级的格式前缀为 00，分别写入两份格式信息。
            int code = mask << 10;
            for (int bit = 14; bit >= 10; --bit)
                if ((code & (1 << bit)) != 0) code ^= 0x537 << (bit - 10);
            code = ((mask << 10) | code) ^ 0x5412;
            for (int i = 0; i < 15; ++i)
            {
                bool dark = (code & (1 << i)) != 0;
                if (i < 8)
                {
                    grid[i < 6 ? i : i + 1, 8] = dark;
                    grid[8, Side - 1 - i] = dark;
                }
                else
                {
                    grid[8, i == 8 ? 7 : 14 - i] = dark;
                    grid[Side - 15 + i, 8] = dark;
                }
            }
            grid[Side - 8, 8] = true;
        }

        static bool Flip(int x, int y, int mask)
        {
            switch (mask)
            {
                case 0: return (x + y) % 2 == 0;
                case 1: return y % 2 == 0;
                case 2: return x % 3 == 0;
                case 3: return (x + y) % 3 == 0;
                case 4: return (y / 2 + x / 3) % 2 == 0;
                case 5: return x * y % 2 + x * y % 3 == 0;
                case 6: return (x * y % 2 + x * y % 3) % 2 == 0;
                default: return ((x + y) % 2 + x * y % 3) % 2 == 0;
            }
        }

        static bool[,] Build(byte[] stream)
        {
            // null 表示尚未放置数据的模块。
            bool?[,] template = new bool?[Side, Side];
            for (int i = 0; i < Side; ++i) template[i, 6] = template[6, i] = i % 2 == 0;
            Target(template, 3, 3, 4);
            Target(template, 3, Side - 4, 4);
            Target(template, Side - 4, 3, 4);
            Target(template, Side - 7, Side - 7, 2);
            int bestScore = int.MaxValue;
            bool[,] best = null;
            for (int mask = 0; mask < 8; ++mask)
            {
                WriteFormat(template, mask);
                bool[,] candidate = new bool[Side, Side];
                int bit = 0;
                bool up = true;
                for (int right = Side - 1; right > 0; right -= 2)
                {
                    if (right == 6) --right;
                    for (int row = 0; row < Side; ++row)
                    for (int x = right; x >= right - 1; --x)
                    {
                        int y = up ? Side - 1 - row : row;
                        if (template[y, x].HasValue) continue;
                        bool value = bit < stream.Length * 8 && (stream[bit / 8] & (128 >> (bit % 8))) != 0;
                        candidate[y, x] = value ^ Flip(x, y, mask);
                        ++bit;
                    }
                    up = !up;
                }
                for (int y = 0; y < Side; ++y)
                for (int x = 0; x < Side; ++x)
                    if (template[y, x].HasValue) candidate[y, x] = template[y, x].Value;
                int score = Penalty(candidate);
                if (score < bestScore) { bestScore = score; best = candidate; }
            }
            return best;
        }

        static int Penalty(bool[,] grid)
        {
            int score = 0, dark = 0;
            for (int y = 0; y < Side; ++y)
            for (int x = 0; x < Side; ++x)
            {
                bool value = grid[y, x];
                if (value) ++dark;
                if (x > 0 && y > 0 && grid[y - 1, x] == value &&
                    grid[y, x - 1] == value && grid[y - 1, x - 1] == value) score += 3;
            }
            score += 10 * (Math.Abs(20 * dark - 10 * Side * Side) / (Side * Side));
            for (int direction = 0; direction < 2; ++direction)
            for (int i = 0; i < Side; ++i)
            {
                int run = 0, pattern = 0;
                bool previous = false;
                for (int j = 0; j < Side; ++j)
                {
                    bool current = direction == 0 ? grid[i, j] : grid[j, i];
                    run = previous == current ? run + 1 : 1;
                    previous = current;
                    if (run >= 5) score += run == 5 ? 3 : 1;
                    pattern = ((pattern << 1) | (current ? 1 : 0)) & 0x7ff;
                    if (j >= 10 && (pattern == 0x5d0 || pattern == 0x05d)) score += 40;
                }
            }
            return score;
        }
    }
}
