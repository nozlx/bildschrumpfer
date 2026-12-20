// Bildschrumpfer – Fotos reinziehen, kleinere Kopien rausbekommen. Die Originale bleiben, wie sie sind.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static class Program
{
    [STAThread]
    static void Main()
    {
        UI.Init();
        Application.Run(new Shrinker());
    }
}

class Item
{
    public string Path, Out, Note;
    public long Before, After;
    public int State; // 0 wartet, 1 läuft, 2 fertig, 3 Fehler
}

static class Engine
{
    static readonly string[] Exts = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" };

    public static bool Supported(string p) { return Exts.Contains(Path.GetExtension(p).ToLowerInvariant()); }

    static ImageCodecInfo Codec(string mime) { return ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == mime); }

    static RotateFlipType Orientation(Image img)
    {
        if (!img.PropertyIdList.Contains(0x0112)) return RotateFlipType.RotateNoneFlipNone;
        int o = img.GetPropertyItem(0x0112).Value[0];
        switch (o)
        {
            case 2: return RotateFlipType.RotateNoneFlipX;
            case 3: return RotateFlipType.Rotate180FlipNone;
            case 4: return RotateFlipType.Rotate180FlipX;
            case 5: return RotateFlipType.Rotate90FlipX;
            case 6: return RotateFlipType.Rotate90FlipNone;
            case 7: return RotateFlipType.Rotate270FlipX;
            case 8: return RotateFlipType.Rotate270FlipNone;
            default: return RotateFlipType.RotateNoneFlipNone;
        }
    }

    // maxSide 0 = Originalgröße. format: 0 JPG, 1 PNG, 2 wie vorher
    public static void Process(Item it, int maxSide, int format, int quality, bool keepMeta)
    {
        using (FileStream fs = new FileStream(it.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (Image src = Image.FromStream(fs, true, false))
        {
            RotateFlipType rot = Orientation(src);
            bool swap = rot == RotateFlipType.Rotate90FlipNone || rot == RotateFlipType.Rotate270FlipNone || rot == RotateFlipType.Rotate90FlipX || rot == RotateFlipType.Rotate270FlipX;
            int w = swap ? src.Height : src.Width, h = swap ? src.Width : src.Height;
            double k = maxSide > 0 && Math.Max(w, h) > maxSide ? (double)maxSide / Math.Max(w, h) : 1;
            int nw = Math.Max(1, (int)Math.Round(w * k)), nh = Math.Max(1, (int)Math.Round(h * k));

            string ext = Path.GetExtension(it.Path).ToLowerInvariant();
            bool toPng = format == 1 || (format == 2 && (ext == ".png" || ext == ".gif"));
            bool alpha = Image.IsAlphaPixelFormat(src.PixelFormat) && toPng;

            using (Bitmap oriented = new Bitmap(src))
            {
                oriented.RotateFlip(rot);
                using (Bitmap dst = new Bitmap(nw, nh, alpha ? PixelFormat.Format32bppArgb : PixelFormat.Format24bppRgb))
                {
                    dst.SetResolution(96, 96);
                    using (Graphics g = Graphics.FromImage(dst))
                    using (ImageAttributes ia = new ImageAttributes())
                    {
                        if (!alpha) g.Clear(Color.White);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(oriented, new Rectangle(0, 0, nw, nh), 0, 0, oriented.Width, oriented.Height, GraphicsUnit.Pixel, ia);
                    }
                    if (keepMeta)
                        foreach (PropertyItem p in src.PropertyItems)
                        {
                            if (p.Id == 0x0112) { p.Value = new byte[] { 1, 0 }; }
                            // GPS-Daten fliegen trotzdem raus
                            if (p.Id >= 0x0000 && p.Id <= 0x001F || p.Id == 0x8825) continue;
                            // eingebettete Vorschaubilder auch
                            if (p.Id >= 0x5000 && p.Id <= 0x5FFF) continue;
                            try { dst.SetPropertyItem(p); } catch { }
                        }

                    string dir = Path.Combine(Path.GetDirectoryName(it.Path), "verkleinert");
                    Directory.CreateDirectory(dir);
                    string name = Path.GetFileNameWithoutExtension(it.Path), outExt = toPng ? ".png" : ".jpg";
                    string target = Path.Combine(dir, name + outExt);
                    for (int i = 2; File.Exists(target); i++) target = Path.Combine(dir, name + " (" + i + ")" + outExt);

                    if (toPng) dst.Save(target, ImageFormat.Png);
                    else
                    {
                        EncoderParameters ep = new EncoderParameters(1);
                        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                        dst.Save(target, Codec("image/jpeg"), ep);
                    }
                    it.Out = target;
                    it.After = new FileInfo(target).Length;
                    it.Note = nw + " × " + nh;
                }
            }
        }
    }
}

class Shrinker : Form
{
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string id);

    static readonly string[] SizeLabels = { "Original", "3840 px", "2560 px", "1920 px", "1280 px", "800 px" };
    static readonly int[] Sizes = { 0, 3840, 2560, 1920, 1280, 800 };
    static readonly string[] FormatLabels = { "JPG", "PNG", "Wie vorher" };
    static readonly string[] QualityLabels = { "Klein", "Gut", "Sehr gut" };
    static readonly int[] Qualities = { 70, 85, 94 };

    readonly List<Item> items = new List<Item>();
    readonly Btn[] sizeBtns = new Btn[6], formatBtns = new Btn[3], qualityBtns = new Btn[3];
    readonly Btn add = new Btn("Bilder auswählen"), go = new Btn("Verkleinern"), open = new Btn("Ordner öffnen"), clear = new Btn("Liste leeren");
    readonly Toggle meta = new Toggle("Aufnahmedatum und Kameradaten behalten (Standort fliegt immer raus)");
    readonly ListBox list = new ListBox();
    int sizeIdx = 3, formatIdx = 0, qualityIdx = 1;
    bool busy, dragOver;

    public Shrinker()
    {
        Text = "Bildschrumpfer";
        Icon = UI.AppIcon();
        BackColor = UI.Bg;
        ClientSize = new Size(UI.P(700), UI.P(700));
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        AllowDrop = true;
        KeyPreview = true;

        add.Size = new Size(UI.P(180), UI.P(40));
        add.Location = new Point(UI.P(260), UI.P(146));
        add.Click += delegate { Browse(); };
        Controls.Add(add);

        MakeRow(sizeBtns, SizeLabels, 236, 88, i => { sizeIdx = i; });
        MakeRow(formatBtns, FormatLabels, 300, 110, i => { formatIdx = i; });
        MakeRow(qualityBtns, QualityLabels, 364, 110, i => { qualityIdx = i; });

        meta.Size = new Size(UI.P(656), UI.P(34));
        meta.Location = new Point(UI.P(22), UI.P(412));
        meta.Font = UI.F(9.5f, false);
        Controls.Add(meta);

        list.Location = new Point(UI.P(22), UI.P(456));
        list.Size = new Size(UI.P(656), UI.P(140));
        list.BorderStyle = BorderStyle.None;
        list.BackColor = UI.Card;
        list.ForeColor = UI.Text;
        list.DrawMode = DrawMode.OwnerDrawFixed;
        list.ItemHeight = UI.P(40);
        list.IntegralHeight = false;
        list.DrawItem += DrawRow;
        list.HandleCreated += delegate { SetWindowTheme(list.Handle, "DarkMode_Explorer", null); };
        list.DoubleClick += delegate { if (list.SelectedIndex >= 0 && items[list.SelectedIndex].Out != null) Process.Start("explorer.exe", "/select,\"" + items[list.SelectedIndex].Out + "\""); };
        Controls.Add(list);

        go.Accent = Color.FromArgb(0, 184, 148);
        go.Size = new Size(UI.P(240), UI.P(48));
        go.Font = UI.F(12, true);
        go.Location = new Point(UI.P(22), UI.P(632));
        open.Size = clear.Size = new Size(UI.P(160), UI.P(48));
        open.Location = new Point(UI.P(276), UI.P(632));
        clear.Location = new Point(UI.P(448), UI.P(632));
        go.Click += delegate { Run(); };
        open.Click += delegate
        {
            Item done = items.FirstOrDefault(i => i.Out != null);
            if (done != null) Process.Start("explorer.exe", "\"" + Path.GetDirectoryName(done.Out) + "\"");
        };
        clear.Click += delegate { if (!busy) { items.Clear(); RefreshList(); } };
        Controls.AddRange(new Control[] { go, open, clear });

        string[] args = Environment.GetCommandLineArgs().Skip(1).Where(a => !a.StartsWith("--")).ToArray();
        AddPaths(args);
        UpdateUi();
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--auto") > 0) Shown += delegate { Run(); };
    }

    void MakeRow(Btn[] arr, string[] labels, int y, int width, Action<int> set)
    {
        for (int i = 0; i < arr.Length; i++)
        {
            int idx = i;
            Btn b = new Btn(labels[i]) { Font = UI.F(9.5f, true), Size = new Size(UI.P(width - 6), UI.P(36)) };
            b.Location = new Point(UI.P(150) + i * UI.P(width), UI.P(y));
            b.Click += delegate { set(idx); UpdateUi(); };
            arr[i] = b; Controls.Add(b);
        }
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); UI.Dark(this); }
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape && !busy) Close(); base.OnKeyDown(e); }

    protected override void OnDragEnter(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && !busy) { e.Effect = DragDropEffects.Copy; dragOver = true; Invalidate(); }
    }
    protected override void OnDragLeave(EventArgs e) { dragOver = false; Invalidate(); }
    protected override void OnDragDrop(DragEventArgs e)
    {
        dragOver = false;
        AddPaths((string[])e.Data.GetData(DataFormats.FileDrop));
        Invalidate();
    }

    void Browse()
    {
        using (OpenFileDialog d = new OpenFileDialog { Multiselect = true, Title = "Bilder auswählen", Filter = "Bilder|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff" })
            if (d.ShowDialog(this) == DialogResult.OK) AddPaths(d.FileNames);
    }

    void AddPaths(IEnumerable<string> paths)
    {
        if (busy) return;
        foreach (string p in paths)
        {
            if (Directory.Exists(p))
            {
                // Ordner: alle Bilder darin, aber nicht die schon verkleinerten
                foreach (string f in Directory.GetFiles(p, "*", SearchOption.AllDirectories))
                    if (Engine.Supported(f) && !f.Contains("\\verkleinert\\")) AddFile(f);
            }
            else if (File.Exists(p) && Engine.Supported(p)) AddFile(p);
        }
        RefreshList();
    }

    void AddFile(string f)
    {
        if (items.Any(i => string.Equals(i.Path, f, StringComparison.OrdinalIgnoreCase))) return;
        items.Add(new Item { Path = f, Before = new FileInfo(f).Length });
    }

    void RefreshList()
    {
        list.BeginUpdate();
        list.Items.Clear();
        foreach (Item i in items) list.Items.Add(i);
        list.EndUpdate();
        UpdateUi();
    }

    void UpdateUi()
    {
        for (int i = 0; i < 6; i++) sizeBtns[i].Accent = i == sizeIdx ? Color.FromArgb(108, 92, 231) : Color.Empty;
        for (int i = 0; i < 3; i++) formatBtns[i].Accent = i == formatIdx ? Color.FromArgb(108, 92, 231) : Color.Empty;
        for (int i = 0; i < 3; i++) { qualityBtns[i].Accent = i == qualityIdx ? Color.FromArgb(108, 92, 231) : Color.Empty; qualityBtns[i].Enabled = formatIdx != 1; }
        go.Enabled = !busy && items.Any(i => i.State == 0);
        go.Text = busy ? "Läuft ..." : "Verkleinern";
        Invalidate(true);
    }

    void Run()
    {
        if (busy) return;
        busy = true;
        UpdateUi();
        int max = Sizes[sizeIdx], fmt = formatIdx, q = Qualities[qualityIdx];
        bool keep = meta.On;
        List<Item> todo = items.Where(i => i.State == 0).ToList();
        Thread t = new Thread(() =>
        {
            foreach (Item it in todo)
            {
                it.State = 1;
                BeginInvoke((Action)(() => list.Invalidate()));
                try { Engine.Process(it, max, fmt, q, keep); it.State = 2; }
                catch (Exception ex) { it.State = 3; it.Note = ex is OutOfMemoryException ? "Kein lesbares Bild" : ex.Message; }
                BeginInvoke((Action)(() => { list.Invalidate(); Invalidate(); }));
            }
            BeginInvoke((Action)(() => { busy = false; UpdateUi(); }));
        }) { IsBackground = true };
        t.Start();
    }

    static string Mb(long b)
    {
        if (b >= 1024 * 1024) return (b / 1048576.0).ToString("0.0") + " MB";
        return Math.Max(1, b / 1024) + " KB";
    }

    void DrawRow(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= items.Count) return;
        Item it = items[e.Index];
        Graphics g = e.Graphics; UI.Hq(g);
        float u = UI.S;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (SolidBrush b = new SolidBrush(sel ? UI.Card2 : UI.Card)) g.FillRectangle(b, e.Bounds);
        Rectangle r = e.Bounds;
        Color dot = it.State == 2 ? Color.FromArgb(46, 196, 120) : it.State == 3 ? Color.FromArgb(235, 77, 75) : it.State == 1 ? Color.FromArgb(255, 190, 60) : UI.Dim;
        using (SolidBrush b = new SolidBrush(dot)) g.FillEllipse(b, r.X + 14 * u, r.Y + r.Height / 2f - 5 * u, 10 * u, 10 * u);
        using (StringFormat sf = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisPath, FormatFlags = StringFormatFlags.NoWrap })
        {
            using (Font f = UI.F(10, false)) using (SolidBrush b = new SolidBrush(UI.Text))
                g.DrawString(Path.GetFileName(it.Path), f, b, new RectangleF(r.X + 34 * u, r.Y, r.Width * 0.45f, r.Height), sf);
            string right;
            if (it.State == 2)
            {
                int pct = it.Before > 0 ? (int)Math.Round(100.0 * (it.Before - it.After) / it.Before) : 0;
                right = Mb(it.Before) + "  →  " + Mb(it.After) + "   " + (pct >= 0 ? "−" + pct : "+" + (-pct)) + " %";
            }
            else if (it.State == 3) right = it.Note;
            else if (it.State == 1) right = "wird verkleinert ...";
            else right = Mb(it.Before);
            sf.Alignment = StringAlignment.Far;
            using (Font f = UI.F(10, it.State == 2)) using (SolidBrush b = new SolidBrush(it.State == 2 ? Color.FromArgb(120, 230, 170) : it.State == 3 ? Color.FromArgb(255, 130, 130) : UI.Dim))
                g.DrawString(right, f, b, new RectangleF(r.X + r.Width * 0.45f, r.Y, r.Width * 0.55f - 14 * u, r.Height), sf);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; UI.Hq(g);
        float u = UI.S;
        int w = ClientSize.Width;
        using (Font f = UI.F(18, true)) using (SolidBrush b = new SolidBrush(UI.Text)) g.DrawString("Bildschrumpfer", f, b, 20 * u, 16 * u);
        using (Font f = UI.F(9.5f, false)) using (SolidBrush b = new SolidBrush(UI.Dim)) g.DrawString("Die Originale bleiben unverändert. Die kleinen Kopien landen im Ordner „verkleinert“.", f, b, 23 * u, 52 * u);

        RectangleF drop = new RectangleF(22 * u, 82 * u, w - 44 * u, 124 * u);
        using (GraphicsPath p = UI.Round(drop, 18 * u))
        {
            using (SolidBrush b = new SolidBrush(dragOver ? Color.FromArgb(50, 108, 92, 231) : UI.Card)) g.FillPath(b, p);
            using (Pen pen = new Pen(dragOver ? Color.FromArgb(160, 140, 255) : Color.FromArgb(80, 255, 255, 255), 2 * u) { DashStyle = DashStyle.Dash }) g.DrawPath(pen, p);
        }
        using (Font f = UI.F(12, true)) UI.Centered(g, dragOver ? "Loslassen!" : "Bilder oder ganze Ordner hier reinziehen", f, UI.Text, new RectangleF(drop.X, drop.Y + 14 * u, drop.Width, 40 * u));

        using (Font f = UI.F(10, true)) using (SolidBrush b = new SolidBrush(UI.Dim))
        {
            g.DrawString("Längste Seite", f, b, 22 * u, 244 * u);
            g.DrawString("Format", f, b, 22 * u, 308 * u);
            g.DrawString("Qualität", f, b, 22 * u, 372 * u);
        }

        // Summe
        List<Item> done = items.Where(i => i.State == 2).ToList();
        string sum;
        if (items.Count == 0) sum = "Noch keine Bilder in der Liste";
        else if (done.Count == 0) sum = items.Count + (items.Count == 1 ? " Bild" : " Bilder") + "  ·  " + Mb(items.Sum(i => i.Before)) + " zusammen";
        else
        {
            long b0 = done.Sum(i => i.Before), b1 = done.Sum(i => i.After);
            sum = done.Count + " von " + items.Count + " fertig  ·  " + Mb(b0) + " → " + Mb(b1) + "  ·  " + Mb(Math.Max(0, b0 - b1)) + " gespart";
        }
        using (Font f = UI.F(9.5f, false)) using (SolidBrush b = new SolidBrush(UI.Dim))
            g.DrawString(sum, f, b, 22 * u, 603 * u);
    }
}
