using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace LanDrop
{
    // 保持系统滚动、选择与键盘行为，只定制每行的显示。
    internal sealed class Rows : ListBox
    {
        readonly bool sending;
        readonly ToolTip tip;
        readonly Action<SharedFile> remove;
        int hovered = -1;
        Transfer[] history = new Transfer[0];
        string[] last = new string[0];

        public Rows(bool outgoing, ToolTip toolTip, Action<SharedFile> onRemove)
        {
            sending = outgoing;
            tip = toolTip;
            remove = onRemove;
            IntegralHeight = false;
            DrawMode = DrawMode.OwnerDrawFixed;
            BorderStyle = BorderStyle.None;
            BackColor = Color.White;
            ItemHeight = Style.Px(58);
            Bounds = new Rectangle(Style.Px(402), Style.Px(sending ? 164 : 464), Style.Px(490), ItemHeight * (sending ? 3 : 2));
            AccessibleName = outgoing ? "分享的文件，按 Delete 移除" : "接收记录";
            Visible = false;
        }

        Transfer Job(object item)
        {
            var file = item as SharedFile;
            if (file == null) return (Transfer)item;
            // 同一文件被多台设备下载时，优先显示仍在传输的任务。
            return history.FirstOrDefault(t => t.Source == file && t.Result == null)
                ?? history.FirstOrDefault(t => t.Source == file);
        }
        string Detail(object item)
        {
            var job = Job(item);
            if (job == null) return "等待手机端下载";
            if (job.Result != null) return job.Result;
            long done = Interlocked.Read(ref job.Done);
            if (done >= job.Size) return sending ? "发送中 100%" : "正在保存 100%";
            return (sending ? "正在发送 " : "正在接收 ") + (int)(done * 100.0 / job.Size) + "%   ·   "
                 + (job.Rate ?? "测速中");
        }

        public void RefreshData(SharedFile[] shared, Transfer[] all)
        {
            history = all;
            object[] rows = sending ? (object[])shared : all.Where(a => a.Source == null).ToArray();
            bool reset = rows.Length != Items.Count;
            if (!reset) for (int i = 0; i < rows.Length; ++i)
                if (!Object.ReferenceEquals(rows[i], Items[i])) { reset = true; break; }
            if (reset)
            {
                BeginUpdate();
                Items.Clear();
                Items.AddRange(rows);
                hovered = -1;
                EndUpdate();
                Visible = rows.Length > 0;
            }
            if (rows.Length == 0) return;
            // 即使包含大量文件，也只刷新当前视口。
            int top = Math.Max(0, TopIndex);
            string[] info = rows.Skip(top).Take(4).Select(r => Detail(r)).ToArray();
            if (reset || !last.SequenceEqual(info)) { last = info; Invalidate(); }
        }

        static string SizeText(long size)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int n = 0;
            double value = size;
            while (value >= 1024 && n < units.Length - 1) { value /= 1024; ++n; }
            return value.ToString("0.#") + " " + units[n];
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count) return;
            var file = Items[e.Index] as SharedFile;
            var job = Job(Items[e.Index]);
            string name = file == null ? job.Name : file.Name;
            long size = file == null ? job.Size : file.Size;
            string detail = Detail(Items[e.Index]);
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var g = e.Graphics;
            float w = e.Bounds.Width / Style.Scale;
            var old = g.Save();
            g.TranslateTransform(0, e.Bounds.Top);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Style.Box(g,0,0,w,57,8,selected ? Style.Back : Color.White);
            Style.Box(g,3,9,36,40,10,Style.Pale);
            Style.Icon(g,"doc",12,20,Style.Green);
            Style.Label(g,name,51,5,w-(sending ? 114 : 56),24,14,Style.Ink,true,false,"Microsoft YaHei UI",true);
            string measure = SizeText(size) + "   ·   ";
            Style.Label(g,measure,51,29,135,22,12,Style.Muted);
            int dx = TextRenderer.MeasureText(g,measure,Style.FontAt(12,false,"Microsoft YaHei UI"),
                         new Size(1000,100),TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width;
            float detailLeft = 51+dx/Style.Scale;
            Style.Label(g,detail,detailLeft,29,w-detailLeft-(sending ? 56 : 6),22,12,
                job == null ? Style.Muted : job.Failed ? Style.Alert : Style.Green);
            if (job != null && job.Result == null && job.Size > 0)
            {
                float total = w - (sending ? 110 : 56);
                Style.Box(g,51,52,total,3,1.5f,Style.Line);
                float progress = total * ((float)Interlocked.Read(ref job.Done) / job.Size);
                if (progress >= 3) Style.Box(g,51,52,progress,3,1.5f,Style.Green);
            }
            if (sending)
            {
                if (e.Index == hovered) Style.Box(g,w-50,13,49,32,8,Style.Hex(0xFFF0ED));
                Style.Label(g,"移除",w-50,13,49,32,13,hovered == e.Index ? Style.Alert : Style.Muted,false,true);
            }
            g.Restore(old);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = IndexFromPoint(e.Location);
            bool link = sending && e.X >= ClientSize.Width - Style.Px(52) && i >= 0;
            int next = link ? i : -1;
            if (hovered != next) { hovered = next; Invalidate(); }
            Cursor = link ? Cursors.Hand : Cursors.Default;
            var file = i < 0 ? null : Items[i] as SharedFile;
            string value = i < 0 ? "" : link ? "停止分享此文件，保留电脑原件" :
                file != null ? file.FullPath : ((Transfer)Items[i]).Name;
            if (tip.GetToolTip(this) != value) tip.SetToolTip(this, value);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e); hovered = -1; Invalidate();
        }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = IndexFromPoint(e.Location);
            if (sending && e.Button == MouseButtons.Left && e.X >= ClientSize.Width - Style.Px(52) && i >= 0)
                remove((SharedFile)Items[i]);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (sending && e.KeyCode == Keys.Delete && SelectedIndex >= 0)
            { e.Handled = true; remove((SharedFile)SelectedItem); }
            else base.OnKeyDown(e);
        }
    }
}
