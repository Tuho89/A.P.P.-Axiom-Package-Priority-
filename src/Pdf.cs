using System.Drawing.Imaging;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace AxiomPackagePriority;

static class Pdf
{
    public const float Width = 842, Height = 595;

    public static byte[] Build(IReadOnlyList<IReadOnlyList<(Bitmap Image, RectangleF Place)>> pages, Color background)
    {
        using var output = new MemoryStream();
        int count = 2 + pages.Sum(p => 2 + p.Count);
        var offsets = new long[count + 1];
        void Text(string text) => output.Write(Encoding.ASCII.GetBytes(text));
        void Begin(int number)
        {
            offsets[number] = output.Position;
            Text($"{number} 0 obj\n");
        }
        void Stream(string dictionary, byte[] data)
        {
            Text($"<< {dictionary} /Length {data.Length} >>\nstream\n");
            output.Write(data);
            Text("\nendstream\nendobj\n");
        }
        string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        output.Write([0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x34, 0x0A, 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A]);
        var first = new int[pages.Count];
        for (int i = 0, next = 3; i < pages.Count; next += 2 + pages[i].Count, i++) first[i] = next;
        Begin(1);
        Text("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Begin(2);
        Text($"<< /Type /Pages /Kids [{string.Join(" ", first.Select(n => $"{n} 0 R"))}] /Count {pages.Count} >>\nendobj\n");
        for (int i = 0; i < pages.Count; i++)
        {
            int page = first[i];
            Begin(page);
            Text($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(Width)} {N(Height)}] /Resources << /XObject << {string.Join(" ", pages[i].Select((_, j) => $"/Im{j} {page + 2 + j} 0 R"))} >> >> /Contents {page + 1} 0 R >>\nendobj\n");
            var content = new StringBuilder($"q {N(background.R / 255.0)} {N(background.G / 255.0)} {N(background.B / 255.0)} rg 0 0 {N(Width)} {N(Height)} re f Q\n");
            for (int j = 0; j < pages[i].Count; j++)
            {
                var r = pages[i][j].Place;
                content.Append($"q {N(r.Width)} 0 0 {N(r.Height)} {N(r.X)} {N(Height - r.Bottom)} cm /Im{j} Do Q\n");
            }
            Begin(page + 1);
            Stream("", Encoding.ASCII.GetBytes(content.ToString()));
            for (int j = 0; j < pages[i].Count; j++)
            {
                var image = pages[i][j].Image;
                Begin(page + 2 + j);
                Stream($"/Type /XObject /Subtype /Image /Width {image.Width} /Height {image.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode", Deflate(Rgb(image)));
            }
        }
        long xref = output.Position;
        Text($"xref\n0 {count + 1}\n0000000000 65535 f \n");
        for (int n = 1; n <= count; n++) Text($"{offsets[n]:D10} 00000 n \n");
        Text($"trailer\n<< /Size {count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return output.ToArray();
    }

    public static RectangleF Fit(Size image, RectangleF box)
    {
        float scale = Math.Min(box.Width / image.Width, box.Height / image.Height);
        return new RectangleF(box.X + (box.Width - image.Width * scale) / 2, box.Y, image.Width * scale, image.Height * scale);
    }

    static byte[] Rgb(Bitmap image)
    {
        var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var row = new byte[image.Width * 3];
            var rgb = new byte[image.Width * image.Height * 3];
            for (int y = 0; y < image.Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                for (int x = 0; x < image.Width; x++)
                {
                    int at = (y * image.Width + x) * 3;
                    (rgb[at], rgb[at + 1], rgb[at + 2]) = (row[x * 3 + 2], row[x * 3 + 1], row[x * 3]);
                }
            }
            return rgb;
        }
        finally
        {
            image.UnlockBits(data);
        }
    }

    static byte[] Deflate(byte[] data)
    {
        using var memory = new MemoryStream();
        using (var zlib = new ZLibStream(memory, CompressionLevel.Optimal, true)) zlib.Write(data);
        return memory.ToArray();
    }
}
