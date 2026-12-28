# Makes the program icon and the shield of the window from the logo. Run it again when the logo changes.
# Small icons are drawn, because the details of the logo cannot be recognised below 40 pixels.
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System; using System.Collections.Generic; using System.Drawing; using System.Drawing.Drawing2D; using System.Drawing.Imaging; using System.IO; using System.Runtime.InteropServices;
public static class Icons {
  static GraphicsPath Shield(float s, float inset) {
    var p = new GraphicsPath(); float i = inset;
    p.AddLine(.5f*s, .02f*s+i, .95f*s-i, .18f*s+i*.7f);
    p.AddLine(.95f*s-i, .18f*s+i*.7f, .95f*s-i, .46f*s);
    p.AddBezier(.95f*s-i, .46f*s, .95f*s-i, .72f*s, .76f*s-i*.4f, .87f*s-i*.8f, .5f*s, .98f*s-i);
    p.AddBezier(.5f*s, .98f*s-i, .24f*s+i*.4f, .87f*s-i*.8f, .05f*s+i, .72f*s, .05f*s+i, .46f*s);
    p.AddLine(.05f*s+i, .46f*s, .05f*s+i, .18f*s+i*.7f); p.CloseFigure(); return p;
  }
  public static Bitmap Small(int size) {
    int k = 8; float s = size*k; var big = new Bitmap(size*k, size*k, PixelFormat.Format32bppArgb);
    using (var g = Graphics.FromImage(big)) { g.SmoothingMode = SmoothingMode.AntiAlias;
      using (var b = new LinearGradientBrush(new RectangleF(0,0,s,s), Color.FromArgb(240,34,44), Color.FromArgb(176,8,18), 90f)) using (var p = Shield(s, 0)) g.FillPath(b, p);
      float l=.27f*s, r=.73f*s, t=.28f*s, m=.70f*s, w=.135f*s;
      using (var n = new GraphicsPath(FillMode.Winding)) {
        n.AddRectangle(new RectangleF(l,t,w,m-t)); n.AddRectangle(new RectangleF(r-w,t,w,m-t));
        n.AddPolygon(new[]{ new PointF(l,t), new PointF(l+w*1.15f,t), new PointF(r,m), new PointF(r-w*1.15f,m) }); g.FillPath(Brushes.White, n); } }
    return Shrink(big, size); }
  static Bitmap Shrink(Image b, int size) { var o = new Bitmap(size, size, PixelFormat.Format32bppArgb); using (var g = Graphics.FromImage(o)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.CompositingQuality = CompositingQuality.HighQuality; using (var a = new ImageAttributes()) { a.SetWrapMode(WrapMode.TileFlipXY); g.DrawImage(b, new Rectangle(0,0,size,size), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, a); } } return o; }
  // Black outside the shield becomes transparent, black inside belongs to it.
  public static Bitmap Mark(string logo, int size) {
    var area = new Rectangle(190, 44, 888, 888); var c = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
    using (var src = new Bitmap(logo)) using (var g = Graphics.FromImage(c)) g.DrawImage(src, new Rectangle(0,0,area.Width,area.Height), area, GraphicsUnit.Pixel);
    var shield = new GraphicsPath(); Func<float,float,PointF> P = (px, py) => new PointF(px-area.X, py-area.Y);
    shield.AddLine(P(628,57), P(1042,205)); shield.AddLine(P(1042,205), P(1042,455)); shield.AddBezier(P(1042,455), P(1036,640), P(900,810), P(628,922)); shield.AddBezier(P(628,922), P(356,810), P(216,640), P(208,455)); shield.AddLine(P(208,455), P(208,205)); shield.CloseFigure();
    var mask = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb); using (var g = Graphics.FromImage(mask)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.FillPath(Brushes.White, shield); }
    var r = new Rectangle(0,0,area.Width,area.Height); var d = c.LockBits(r, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb); var e = mask.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var x = new byte[d.Stride*d.Height]; var y = new byte[x.Length]; Marshal.Copy(d.Scan0, x, 0, x.Length); Marshal.Copy(e.Scan0, y, 0, y.Length);
    for (int i = 0; i < x.Length; i += 4) { double inside = y[i+3]/255.0; int max = Math.Max(x[i], Math.Max(x[i+1], x[i+2])); double soft = Math.Max(0, (max-24)/231.0) * Math.Max(0, Math.Min(1, (820 - area.Y - i/d.Stride)/80.0)); /* Not the light and the name below the shield. */ double a = Math.Max(inside, soft); 
      if (inside < 1 && max > 0 && a > 0) for (int k = 0; k < 3; k++) x[i+k] = (byte)Math.Min(255, x[i+k]*(inside + (1-inside)*Math.Min(255.0/max, 1/a))); x[i+3] = (byte)(a*255); }
    Marshal.Copy(x, 0, d.Scan0, x.Length); c.UnlockBits(d); mask.UnlockBits(e); return Shrink(c, size); }
  public static void Ico(string logo, string file) {
    var images = new List<byte[]>(); var sizes = new[]{16,20,24,32,40,48,64,128,256};
    foreach (int s in sizes) using (var b = s < 48 ? Small(s) : Mark(logo, s)) using (var m = new MemoryStream()) { b.Save(m, ImageFormat.Png); images.Add(m.ToArray()); }
    using (var w = new BinaryWriter(File.Create(file))) { w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length); int at = 6+16*sizes.Length;
      for (int i = 0; i < sizes.Length; i++) { w.Write((byte)(sizes[i]%256)); w.Write((byte)(sizes[i]%256)); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(images[i].Length); w.Write(at); at += images[i].Length; }
      foreach (var i in images) w.Write(i); } }
}
'@
$root = Split-Path $PSScriptRoot; $logo = Join-Path $root 'logo\Nexus Cyber Shield Logo.png'; $assets = Join-Path $root 'src\Nexus.App\Assets'
[Icons]::Ico($logo, (Join-Path $assets 'nexus.ico'))
$m = [Icons]::Mark($logo, 192); $m.Save((Join-Path $assets 'shield.png'), 'Png'); $m.Dispose()
$src = [Drawing.Image]::FromFile($logo); $o = New-Object Drawing.Bitmap 480, 480; $g = [Drawing.Graphics]::FromImage($o); $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.DrawImage($src, 0, 0, 480, 480); $g.Dispose(); $src.Dispose()
$o.Save((Join-Path $root 'docs\images\logo.png'), 'Png'); $o.Dispose()
