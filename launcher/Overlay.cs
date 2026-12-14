using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace BridgeLauncher
{
    /// <summary>Click-through, always-on-top layered window that draws Liftoff's OSD (osd.bin, written by the plugin) over Grounded's window.
    /// Works with windowed / borderless Grounded; exclusive fullscreen hides overlays.</summary>
    sealed class OsdOverlay : Form
    {
        static readonly string OsdPath = Path.Combine(Bridge.Dir, "osd.bin");
        uint lastSeq; Bitmap osd; readonly Timer timer = new Timer { Interval = 33 };
        public bool FlipVertical = true;     // Unity readback is bottom-up; flip once verified in-game

        const int WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

        public OsdOverlay()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(0, 0, 640, 360);
            timer.Tick += (s, e) => Tick(); timer.Start();
        }

        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE; return cp; }
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pDst, ref SIZE size, IntPtr src, ref POINT pSrc, int key, ref BLENDFUNCTION bf, int flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);

        bool ReadFrame()
        {
            try
            {
                var fi = new FileInfo(OsdPath); if (!fi.Exists) return false;
                byte[] d;
                using (var f = new FileStream(OsdPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                { d = new byte[f.Length]; int off = 0; while (off < d.Length) { int r = f.Read(d, off, d.Length - off); if (r <= 0) break; off += r; } }
                if (d.Length < 20 || BitConverter.ToUInt32(d, 0) != 0x3144534Fu) return false;
                uint seq = BitConverter.ToUInt32(d, 4); int w = BitConverter.ToInt32(d, 8), h = BitConverter.ToInt32(d, 12);
                if (w <= 0 || h <= 0 || d.Length != 16 + w * h * 4 + 4 || BitConverter.ToUInt32(d, d.Length - 4) != seq || seq == lastSeq) return false;
                lastSeq = seq;
                var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                var row = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    int sy = FlipVertical ? h - 1 - y : y;
                    Buffer.BlockCopy(d, 16 + sy * w * 4, row, 0, w * 4);
                    for (int x = 0; x < w; x++)   // straight alpha -> premultiplied
                    {
                        int a = row[x * 4 + 3]; if (a == 255) continue;
                        row[x * 4] = (byte)(row[x * 4] * a / 255); row[x * 4 + 1] = (byte)(row[x * 4 + 1] * a / 255); row[x * 4 + 2] = (byte)(row[x * 4 + 2] * a / 255);
                    }
                    Marshal.Copy(row, 0, bd.Scan0 + y * bd.Stride, w * 4);
                }
                bmp.UnlockBits(bd);
                var old = osd; osd = bmp; old?.Dispose();
                return true;
            }
            catch { return false; }
        }

        void Tick()
        {
            var procs = Process.GetProcessesByName("Maine-Win64-Shipping");
            if (procs.Length == 0 || procs[0].MainWindowHandle == IntPtr.Zero) { if (Visible) Hide(); return; }
            IntPtr hwnd = procs[0].MainWindowHandle;
            GetClientRect(hwnd, out RECT rc); var origin = new POINT(); ClientToScreen(hwnd, ref origin);
            int W = rc.Right - rc.Left, H = rc.Bottom - rc.Top; if (W < 16 || H < 16) return;
            ReadFrame();
            if (osd == null) return;
            if (!Visible) Show();
            using (var scaled = new Bitmap(W, H, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(scaled)) { g.Clear(Color.Transparent); g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear; g.DrawImage(osd, 0, 0, W, H); }
                IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), hbmp = scaled.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hbmp);
                var size = new SIZE { cx = W, cy = H }; var src = new POINT(); var dst = origin;
                var bf = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref bf, 2);
                SelectObject(mem, old); DeleteObject(hbmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
            }
        }

        protected override void Dispose(bool disposing) { timer.Stop(); osd?.Dispose(); base.Dispose(disposing); }
    }
}
