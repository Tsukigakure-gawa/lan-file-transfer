using System;
using System.IO;
using System.Net;
using System.Text;

namespace LanDrop
{
    // 只用于测试。只监听本机回环地址，控制管道断开时自动退出。
    internal static class Harness
    {
        static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length != 2) return 1;
            var state = new TransferState(args[0], Path.GetFileName(args[0]));
            state.Add(args[1]);
            var adapter = new Adapter(IPAddress.Loopback, IPAddress.Parse("255.0.0.0"), "回环测试");
            using (var session = new LanServer(adapter, state))
            {
                Console.WriteLine(session.Url);
                Console.WriteLine(session.Code);
                Console.Out.Flush();
                Console.ReadLine();
            }
            return 0;
        }
    }
}
