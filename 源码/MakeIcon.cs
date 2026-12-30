using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace LanDrop
{
    class MakeIcon
    {
        static void Main(string[] args)
        {
            int[] sizes = { 16,20,24,32,40,48,64,128,256 };
            using (var output = new BinaryWriter(File.Create(args[0])))
            using (var bytes = new MemoryStream())
            {
                output.Write((short)0);
                output.Write((short)1);
                output.Write((short)sizes.Length);
                foreach (int size in sizes)
                {
                    int offset = (int)bytes.Length;
                    using (var img = new Bitmap(size,size))
                    using (var g = Graphics.FromImage(img))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        Style.Scale = size / 64f;
                        Style.Mark(g,1,1,62);
                        using (var item = new MemoryStream())
                        {
                            img.Save(item,ImageFormat.Png);
                            item.WriteTo(bytes);
                        }
                    }
                    output.Write((byte)size); output.Write((byte)size);
                    output.Write((short)0); output.Write((short)1); output.Write((short)32);
                    output.Write((int)bytes.Length - offset);
                    output.Write(6 + 16 * sizes.Length + offset);
                }
                output.Write(bytes.ToArray());
            }
        }
    }
}
