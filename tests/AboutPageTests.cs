using System.Drawing.Imaging;
using System.Reflection;
using AxiomPackagePriority;

static class AboutPageTests
{
    public static void Run(Action<bool, string> check)
    {
        Exception? error = null;
        var paint = typeof(Control).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var thread = new Thread(() =>
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                var sizes = new List<string>();
                float full = 0;
                foreach (var (w, h) in new[] { (748, 386), (968, 780) })
                {
                    using var page = new AboutPage("0.1.0") { Size = new Size(w, h) };
                    using var picture = new Bitmap(w, h);
                    using (var g = Graphics.FromImage(picture))
                    {
                        g.Clear(page.BackColor);
                        paint.Invoke(page, [new PaintEventArgs(g, new Rectangle(0, 0, w, h))]);
                    }
                    string file = Path.Combine(AppContext.BaseDirectory, $"about_page_{w}x{h}.png");
                    picture.Save(file, ImageFormat.Png);
                    sizes.Add($"{w}x{h}: content {page.ContentHeight:0} px high, {Path.GetFileName(file)}");
                    if (w == 968) full = page.ContentHeight;
                    check(page.Version == "Version 0.1.0" && !page.IsHandleCreated, $"about page {w}x{h} painted without a window, version line \"{page.Version}\"");
                }
                check(full > 0 && full <= 778, $"about page at the full window size fits without scrolling: {string.Join("; ", sizes)}");
                check(AboutPage.Builder == "Tuho" && AboutPage.Features.Length == 6 && AboutPage.Features.All(f => f.Text.Length <= 120) && AboutPage.Tagline.Length <= 160,
                    $"about page: built by {AboutPage.Builder}, a {AboutPage.Tagline.Length}-character tagline and {AboutPage.Features.Length} features of at most 120 characters each ({string.Join(", ", AboutPage.Features.Select(f => $"{f.Title} {f.Text.Length}"))})");
                using var window = new AppWindow(() => [], _ => { }, () => { }, "0.1.0");
                window.Size = window.MaximumSize;
                window.ShowPage("About");
                var about = window.Controls.OfType<AboutPage>().ToList();
                check(about.Count == 1 && about[0].Bounds.Width > 0 && about[0].Version == "Version 0.1.0" && !window.Controls.OfType<TextBox>().Any(),
                    $"the window's About page is the new page ({about.Count}, {about.FirstOrDefault()?.Bounds}), no text box with the README any more ({window.Controls.OfType<TextBox>().Count()})");
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) check(false, "about page checks stopped by " + error.GetBaseException());
    }
}
