using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using System.Reflection;

[assembly: AssemblyTitle("局域网快传")]
[assembly: AssemblyProduct("局域网快传")]
[assembly: AssemblyDescription("通过同一局域网在手机浏览器与 Windows 之间传送文件")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace LanDrop
{
    internal static class Program
    {
        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);

        static string Downloads()
        {
            IntPtr path;
            int hr = SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"),0,IntPtr.Zero,out path);
            if (hr == 0 && path != IntPtr.Zero)
            {
                string folder = Marshal.PtrToStringUni(path);
                Marshal.FreeCoTaskMem(path);
                if (!String.IsNullOrEmpty(folder) && !folder.StartsWith(@"\\")) return folder;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        }

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool loopback = Array.IndexOf(args, "--loopback") >= 0;
            bool first;
            using (var instance = new Mutex(true,@"Local\LanDrop-E634003C68EA-1" + (loopback ? "-local" : ""),out first))
            {
                if (!first)
                {
                    var handle = FindWindow(null,"局域网快传");
                    if (handle != IntPtr.Zero) { ShowWindow(handle,9); SetForegroundWindow(handle); }
                    return;
                }
                try
                {
                    var files = new TransferState(Path.Combine(Downloads(),"局域网快传"), @"下载\局域网快传");
                    Application.Run(new Desktop(files,loopback));
                }
                catch (Exception ex)
                {
                    MessageBox.Show("无法启动。请检查本机的网络和下载文件夹。\n" + ex.Message,
                        "局域网快传",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                }
            }
        }
    }
}
