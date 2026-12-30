using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Windows.Forms;
using UI = LanDrop.Style;

namespace LanDrop
{
    internal sealed class Desktop : Form
    {
        readonly TransferState files;
        readonly bool localTest;
        readonly Timer timer = new Timer { Interval = 350 };
        readonly ToolTip tip = new ToolTip { InitialDelay = 350 };
        readonly Rows outgoing, incoming;
        readonly ActionButton toggle, copy, network, choose, drop;
        readonly ContextMenuStrip adapters = new ContextMenuStrip();
        LanServer server;
        Bitmap qr;
        int count, received, counter;
        bool online, dragging;
        string reason = "已停止共享";
        string message = "";
        DateTime messageUntil;

        public Desktop(TransferState state, bool loopback)
        {
            localTest = loopback;
            files = state;
            Text = "局域网快传";
            StartPosition = FormStartPosition.CenterScreen;
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            DoubleBuffered = true;
            BackColor = UI.Back;
            AutoScaleMode = AutoScaleMode.None;
            using (var screen = Graphics.FromHwnd(IntPtr.Zero))
            {
                var area = Screen.PrimaryScreen.WorkingArea;
                UI.Scale = Math.Min(screen.DpiX / 96f, Math.Min((area.Width - 32) / 940f, (area.Height - 62) / 648f));
            }
            ClientSize = new Size(UI.Px(940), UI.Px(648));
            Font = UI.FontAt(14, false, "Microsoft YaHei UI");

            choose = AddButton("选择文件", 758,101,134,42, false, DrawChoose, Pick);
            drop = AddButton("点击选择或拖入文件", 402,161,490,177, false, DrawDrop, Pick);
            var open = AddButton("打开文件夹",754,393,138,37,false,DrawFolder,OpenFolder);
            tip.SetToolTip(open, files.Folder);
            copy = AddButton("复制网址",294,434,48,42,false,DrawCopy,CopyAddress);
            tip.SetToolTip(copy, "复制短网址，连接时还需配对码");
            network = AddButton("选择网络",562,22,208,39,true,DrawNetwork,ChooseNetwork);
            tip.SetToolTip(network,"选择手机和电脑共同连接的网络");
            toggle = AddButton("开始共享",788,21,126,41,true,DrawToggle,Toggle);
            AddButton("连接帮助",803,605,109,36,true,DrawHelp,Help);
            outgoing = new Rows(true,tip,RemoveFile);
            incoming = new Rows(false,tip,null);
            Controls.Add(outgoing);
            Controls.Add(incoming);
            AllowDrop = true;
            DragEnter += EnterFiles;
            DragLeave += delegate { dragging = false; Invalidate(); drop.Invalidate(); };
            DragDrop += delegate(object sender, DragEventArgs e)
            {
                dragging = false;
                Invalidate(); drop.Invalidate();
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                    PutFiles((string[])e.Data.GetData(DataFormats.FileDrop));
            };
            KeyPreview = true;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Control && e.KeyCode == Keys.O) { e.Handled = true; Pick(); }
                if (e.KeyCode == Keys.F1) { e.Handled = true; Help(); }
            };
            timer.Tick += Tick;
            FormClosed += delegate
            {
                timer.Dispose();
                End();
                adapters.Dispose();
                tip.Dispose();
            };
            Load += delegate
            {
                Start(null);
                UpdateRows();
                timer.Start();
            };
        }

        ActionButton AddButton(string name,int x,int y,int w,int h,bool outside,Action<Graphics,bool> draw,Action click)
        {
            var b = new ActionButton(name,UI.Rect(x,y,w,h),outside ? UI.Back : Color.White,draw,click);
            Controls.Add(b);
            return b;
        }

        Adapter[] Networks()
        {
            if (localTest) return new[] { new Adapter(IPAddress.Loopback, IPAddress.Parse("255.0.0.0"), "本机测试") };
            try { return Adapter.Find(); }
            catch (System.Net.NetworkInformation.NetworkInformationException) { return new Adapter[0]; }
        }
        void Start(Adapter adapter)
        {
            End();
            if (adapter == null) adapter = Networks().FirstOrDefault();
            if (adapter == null) { reason = "未找到局域网"; Invalidate(); return; }
            try
            {
                server = new LanServer(adapter,files);
                qr = Qr.Make(server.Url, UI.Px(225));
                copy.Visible = true;
                toggle.Text = toggle.AccessibleName = "停止共享";
                network.AccessibleName = "网络 " + adapter;
                tip.SetToolTip(network,adapter + "，点击切换网络");
            }
            catch (Exception)
            {
                End();
                reason = "无法启动共享";
                Note("请确认电脑已连接局域网，然后重试。");
            }
            Invalidate(true);
        }
        void End()
        {
            if (server != null) server.Dispose();
            server = null;
            if (qr != null) qr.Dispose();
            qr = null;
            copy.Visible = false;
            toggle.Text = toggle.AccessibleName = "开始共享";
            network.AccessibleName = "选择网络";
            tip.SetToolTip(network,"选择手机和电脑共同连接的网络");
            online = false;
            message = "";
            reason = "已停止共享";
            Invalidate(true);
        }
        void Toggle()
        {
            if (server == null) Start(null);
            else End();
        }

        void ChooseNetwork()
        {
            adapters.Items.Clear();
            var choices = Networks();
            foreach (var item in choices)
            {
                var entry = new ToolStripMenuItem(item.ToString());
                entry.Checked = server != null && server.Network.Address.Equals(item.Address);
                entry.Click += delegate { if (!entry.Checked) Start(item); };
                adapters.Items.Add(entry);
            }
            if (choices.Length == 0) adapters.Items.Add("未找到可用网络").Enabled = false;
            adapters.Items.Add(new ToolStripSeparator());
            adapters.Items.Add(server == null ? "重新检测并开始共享" : "重启共享并更换配对码",null,
                delegate { Start(server == null ? null : server.Network); });
            adapters.Show(network,0,network.Height);
        }

        void Tick(object sender,EventArgs args)
        {
            if (server != null && (server.Closed || (++counter % 14 == 0 &&
                !Networks().Any(n => n.Address.Equals(server.Network.Address) && n.Mask.Equals(server.Network.Mask)))))
            {
                End();
                reason = "网络连接已断开";
            }
            bool current = server != null && server.RecentlyOnline;
            if (current != online) { online = current; Invalidate(); }
            if (message != "" && DateTime.UtcNow > messageUntil) { message = ""; Invalidate(); }
            UpdateRows();
        }
        void UpdateRows()
        {
            var all = files.History;
            foreach (var job in all) job.SampleRate();
            var shared = files.Files;
            int total = all.Count(t => t.Source == null);
            if (total != received || count != shared.Length)
            {
                received = total;
                count = shared.Length;
                drop.Visible = count == 0;
                Invalidate();
            }
            outgoing.RefreshData(shared, all);
            incoming.RefreshData(shared, all);
        }
        void Note(string text)
        {
            message = text;
            messageUntil = DateTime.UtcNow.AddSeconds(5);
            Invalidate();
        }
        void EnterFiles(object sender, DragEventArgs e)
        {
            dragging = e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effect = dragging ? DragDropEffects.Copy : DragDropEffects.None;
            Invalidate(); drop.Invalidate();
        }
        void Pick()
        {
            using (var chooseFile = new OpenFileDialog {
                Title = "选择要分享给手机的文件", Multiselect = true, RestoreDirectory = true,
                Filter = "所有文件 (*.*)|*.*", CheckFileExists = true, DereferenceLinks = false })
            {
                if (chooseFile.ShowDialog(this) == DialogResult.OK) PutFiles(chooseFile.FileNames);
            }
        }
        void PutFiles(string[] paths)
        {
            int added = 0, failed = 0;
            foreach (string path in paths)
            {
                try { if (files.Add(path)) ++added; }
                catch (Exception) { ++failed; }
            }
            UpdateRows();
            if (failed > 0) Note("有 " + failed + " 项未添加。请选择可读取的本机普通文件，不支持文件夹。");
            else if (added == 0) Note("这些文件已在列表中。");
            else if (server == null) Note("文件已添加。点击“开始共享”后，手机才能下载。");
            else Note("已添加 " + added + " 个文件，手机上的列表会自动更新。");
        }
        void RemoveFile(SharedFile file)
        {
            if (server == null) files.Remove(file);
            else server.Remove(file);
            UpdateRows();
            Note("已从列表移除，电脑上的原文件已保留。");
        }
        void OpenFolder()
        {
            try
            {
                Directory.CreateDirectory(files.Folder);
                Process.Start(new ProcessStartInfo { FileName = files.Folder, UseShellExecute = true });
            }
            catch (Exception) { MessageBox.Show(this,"无法打开保存位置，请检查文件夹权限。\n" + files.Folder, Text); }
        }
        void CopyAddress()
        {
            if (server == null) return;
            try { Clipboard.SetText(server.BaseUrl); Note("已复制网址。在手机浏览器打开后，输入本次配对码。"); }
            catch (Exception) { Note("剪贴板暂不可用，请手动输入网址。"); }
        }
        void Help()
        {
            MessageBox.Show(this,
                "1. 让手机和电脑连接同一局域网，避开访客网络和设备隔离。电脑用网线也可以。\n\n" +
                "2. 用手机相机扫码，或在浏览器地址栏输入电脑显示的完整短网址（含 http:// 和端口），再输入六位配对码。\n\n" +
                "3. 如果无法访问，检查右上角选择的网卡、VPN 和 Windows 防火墙。只在可信的专用网络上按需允许本程序通信。\n\n" +
                "4. 关闭窗口或点击“停止共享”即断开所有连接。重新开始会更换二维码和配对码，原分享列表仍在当前窗口中。\n\n" +
                "文件通过局域网 HTTP 明文传输，请仅在可信网络使用。", "连接帮助",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }

        void DrawChoose(Graphics g,bool hover)
        {
            UI.Box(g,1,1,132,40,11,hover ? UI.Hex(0x006659) : UI.Green);
            UI.Icon(g,"plus",20,12,Color.White);
            UI.Label(g,"选择文件",45,0,83,42,15,Color.White,true);
        }
        void DrawDrop(Graphics g,bool hover)
        {
            bool hot = hover || dragging;
            UI.Box(g,1,1,488,175,14,hot ? UI.Pale : UI.Hex(0xF6FBFA),
                hot ? UI.Green : UI.Hex(0xA8CFC5),1.25f,true);
            UI.Outbox(g,245,28);
            UI.Label(g,dragging ? "松开鼠标添加文件" : "把文件拖到这里",0,84,490,31,17,UI.Ink,true,true);
            UI.Label(g,"支持一次添加多个文件，手机端可逐个下载",0,117,490,25,13,UI.Muted,false,true);
        }
        void DrawFolder(Graphics g,bool hover)
        {
            UI.Box(g,1,1,136,35,10,hover ? UI.Hex(0xCFF0E5) : UI.Pale);
            UI.Icon(g,"folder",19,9,UI.Green);
            UI.Label(g,"打开文件夹",45,0,88,37,14,UI.Green,true);
        }
        void DrawHelp(Graphics g,bool hover)
        {
            if (hover) UI.Box(g,1,1,107,34,9,UI.Pale);
            UI.Icon(g,"help",13,9,UI.Green);
            UI.Label(g,"连接帮助",38,0,68,36,13,UI.Green,true);
        }
        void DrawCopy(Graphics g,bool hover)
        {
            UI.Box(g,5,2,38,38,11,hover ? UI.Pale : UI.Back);
            UI.Icon(g,"copy",15,12,UI.Green);
        }
        void DrawToggle(Graphics g,bool hover)
        {
            bool live = server != null;
            Color color = live ? UI.Alert : Color.White;
            UI.Box(g,1,1,124,39,11,live ? (hover ? UI.Hex(0xFFF2EF) : Color.White) : UI.Green,
                live ? UI.Hex(0xE7D9D6) : UI.Green);
            UI.Icon(g,live ? "stop" : "start",18,11,color);
            UI.Label(g,live ? "停止共享" : "开始共享",45,0,76,41,15,color,true);
        }
        void DrawNetwork(Graphics g,bool hover)
        {
            string name = server == null ? "选择网络" : server.Network.Name;
            int w = Math.Min(208,78 + (int)(TextRenderer.MeasureText(g,name,Font).Width / UI.Scale));
            int left = 208 - w;
            if (hover) UI.Box(g,left,1,w-1,37,10,UI.Pale);
            UI.Icon(g,"wifi",left+10,10,UI.Muted);
            UI.Label(g,name,left+36,0,w-64,39,14,UI.Muted,false,true);
            UI.Stroke(g,UI.Muted,1.5f,186,18,190,22,194,18);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            UI.Mark(g,26,20,42);
            UI.Label(g,"局域网快传",82,17,153,46,24,UI.Ink,true);
            Color status = server == null ? UI.Muted : UI.Green;
            UI.Circle(g,239,41,8,server == null ? UI.Line : UI.Hex(0xD4F0E5));
            UI.Circle(g,239,41,4,status);
            UI.Label(g,server == null ? "共享已关闭" : online ? "已连接设备" : "共享中",254,23,232,36,14,status,true);

            Card(g,26,82,336,516,false);
            Card(g,380,82,534,278,dragging);
            Card(g,380,378,534,220,false);
            DrawConnection(g);
            UI.Label(g,"发到手机",404,100,105,43,20,UI.Ink,true);
            if (count > 0) CountBadge(g,504,108,count);
            if (count > 0)
                UI.Label(g,dragging ? "松开鼠标添加文件" : "也可以拖入文件",570,101,170,42,13,UI.Muted,false,true);
            UI.Label(g,"从手机接收",404,389,125,43,20,UI.Ink,true);
            if (received > 0) CountBadge(g,525,397,received);
            UI.Label(g,"保存到  " + files.Folder,404,432,486,24,13,UI.Muted,false,false,"Microsoft YaHei UI",true);
            if (received == 0)
            {
                UI.Inbox(g,510,518);
                UI.Label(g,"等待手机发送文件",553,488,310,30,16,UI.Ink,true);
                UI.Label(g,"在手机上轻点“选择文件并发送”",553,518,316,28,13,UI.Muted);
            }
            UI.Icon(g,"shield",27,614,UI.Muted);
            UI.Label(g,message != "" ? message : "仅在可信网络使用，请勿转发二维码或配对码。关闭窗口即可停止共享。",
                53,605,738,36,13,message == "" ? UI.Muted : UI.Green);
        }
        void DrawConnection(Graphics g)
        {
            if (server == null)
            {
                UI.Circle(g,194,266,46,UI.Back);
                UI.Mark(g,170,242,48);
                UI.Label(g,reason,47,326,294,41,21,UI.Ink,true,true);
                UI.Label(g,"连接局域网后，点击右上角",47,376,294,23,14,UI.Muted,false,true);
                UI.Label(g,"“开始共享”获取新的二维码和配对码",47,400,294,23,14,UI.Muted,false,true);
                return;
            }
            UI.Label(g,"手机扫码直连",40,101,308,32,20,UI.Ink,true,true);
            UI.Label(g,"请将手机和电脑接入同一局域网",40,133,308,24,13,UI.Muted,false,true);
            if (qr != null) g.DrawImageUnscaled(qr,UI.Px(194)-qr.Width/2,UI.Px(272)-qr.Height/2);
            UI.Stroke(g,UI.Line,1,51,396,130,396);
            UI.Stroke(g,UI.Line,1,258,396,337,396);
            UI.Label(g,"或手动连接",133,381,122,29,14,UI.Muted,true,true);
            UI.Label(g,"在手机浏览器输入网址",50,414,268,24,13,UI.Muted);
            // IPv4 四段都较长、且系统分配了五位端口时也必须显示完整网址。
            float addressSize = 18;
            while (addressSize > 12 && TextRenderer.MeasureText(g, server.BaseUrl, UI.FontAt(addressSize,true,"Segoe UI"),
                new Size(1600,100), TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width > UI.Px(243))
                addressSize -= .5f;
            UI.Label(g,server.BaseUrl,50,438,245,32,addressSize,UI.Ink,true,false,"Segoe UI");
            UI.Label(g,"输入本次配对码",50,480,280,25,13,UI.Muted);
            for (int i=0;i<6;i++)
            {
                int x = 50+i*48+(i>=3 ? 6 : 0);
                UI.Box(g,x,514,42,55,10,UI.Pale);
                UI.Label(g,server.Code[i].ToString(),x,513,42,55,28,UI.Green,true,true,"Segoe UI");
            }
        }
        static void Card(Graphics g,int x,int y,int w,int h,bool hot)
        {
            UI.Box(g,x,y+3,w,h,20,UI.Hex(0xEAF1EF));
            UI.Box(g,x,y,w,h,20,Color.White,hot ? UI.Green : UI.Line,hot ? 2 : 1);
        }
        static void CountBadge(Graphics g,int x,int y,int number)
        {
            int w = number > 99 ? 55 : 35;
            UI.Box(g,x,y,w,26,9,UI.Pale);
            UI.Label(g,number.ToString(),x,y,w,26,14,UI.Green,true,true,"Segoe UI");
        }
    }
}
