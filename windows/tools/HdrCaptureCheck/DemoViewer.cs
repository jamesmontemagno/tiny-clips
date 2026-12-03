using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using TinyClips.Core.Capture;

namespace TinyClips.Tools.HdrCaptureCheck;

/// <summary>
/// --demo: shows or records the bug. Both test windows look identical on screen, so this window
/// shows what a capture of each returns, side by side, every time Capture is clicked.
/// </summary>
internal static class DemoViewer
{
    public static Task RunAsync(nint fp16Window, nint bgra8Window, Func<nint, byte[]> captureBgra8, ScreenCaptureService service)
    {
        // Stack the two test windows on the left of the work area of the display the FP16 window opened
        // on, since its clear color is calibrated to that display's SDR white; the viewer fills the rest.
        var area = Screen.FromHandle(fp16Window).WorkingArea;
        var testHeight = (area.Height - 60) / 2;
        var testWidth = Math.Min(800, testHeight * 8 / 5);
        MoveWindow(fp16Window, area.Left + 20, area.Top + 20, testWidth, testHeight, true);
        MoveWindow(bgra8Window, area.Left + 20, area.Top + 40 + testHeight, testWidth, testHeight, true);
        var viewerBounds = new Rectangle(area.Left + testWidth + 40, area.Top + 20, Math.Min(1500, area.Width - testWidth - 60), area.Height - 40);

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                Application.EnableVisualStyles();
                var form = Build(fp16Window, bgra8Window, captureBgra8, service);
                form.Load += (_, _) => form.Bounds = viewerBounds;
                Application.Run(form);
                done.TrySetResult();
            }
            catch (Exception ex)
            {
                done.TrySetException(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static Form Build(nint fp16Window, nint bgra8Window, Func<nint, byte[]> captureBgra8, ScreenCaptureService service)
    {
        var form = new Form
        {
            Text = "HDR capture viewer",
            StartPosition = FormStartPosition.Manual,
            BackColor = Color.White,
            Font = new Font("Segoe UI", 12f),
        };

        var intro = new Label
        {
            Dock = DockStyle.Top,
            Height = 90,
            Padding = new Padding(12, 10, 12, 0),
            Text = "Both windows on the left are filled with the same sRGB gray 64 and look the same on screen. "
                + "Click Capture to grab each window with Windows.Graphics.Capture and show the result.",
        };
        var button = new Button { Text = "Capture both windows", Dock = DockStyle.Top, Height = 56, Font = new Font("Segoe UI", 14f, FontStyle.Bold) };

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3, Padding = new Padding(8) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        grid.Controls.Add(Header(""), 0, 0);
        grid.Controls.Add(Header("8-bit capture (B8G8R8A8)\nwhat screenshot tools get"), 1, 0);
        grid.Controls.Add(Header("FP16 capture ÷ SDR white\ncorrected"), 2, 0);
        grid.Controls.Add(Header("Window with an FP16 scRGB swap chain\n(as Chrome and Edge use for wide-gamut content)"), 0, 1);
        grid.Controls.Add(Header("Window with a BGRA8 swap chain\n(ordinary window)"), 0, 2);

        var error = new Label { Dock = DockStyle.Top, Height = 0, Padding = new Padding(12, 6, 12, 0), ForeColor = Color.Firebrick };
        var cells = new (Cell Old, Cell Fixed)[2];
        for (var row = 0; row < 2; row++)
        {
            cells[row] = (new Cell(), new Cell());
            grid.Controls.Add(cells[row].Old.Panel, 1, row + 1);
            grid.Controls.Add(cells[row].Fixed.Panel, 2, row + 1);
        }

        button.Click += async (_, _) =>
        {
            button.Enabled = false;
            error.Height = 0;
            try
            {
                var windows = new[] { fp16Window, bgra8Window };
                for (var row = 0; row < 2; row++)
                {
                    var frame = await service.CaptureAsync(CaptureTarget.Window(windows[row]));
                    cells[row].Old.Show(captureBgra8(windows[row]), frame.Width, frame.Height);
                    cells[row].Fixed.Show(frame.BgraPixels, frame.Width, frame.Height);
                }
            }
            catch (Exception ex)
            {
                error.Text = $"Capture failed: {ex.Message}";
                error.Height = 40;
            }
            finally
            {
                button.Enabled = true;
            }
        };

        form.Controls.Add(grid);
        form.Controls.Add(error);
        form.Controls.Add(button);
        form.Controls.Add(intro);
        return form;
    }

    private static Label Header(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        Font = new Font("Segoe UI", 12f, FontStyle.Bold),
    };

    private sealed class Cell
    {
        private readonly PictureBox picture = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Gainsboro };
        private readonly Label value = new() { Dock = DockStyle.Bottom, Height = 48, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 18f, FontStyle.Bold) };

        public Cell()
        {
            Panel.Controls.Add(picture);
            Panel.Controls.Add(value);
            value.Text = "not captured yet";
            value.ForeColor = Color.Gray;
        }

        public Panel Panel { get; } = new() { Dock = DockStyle.Fill, Padding = new Padding(6) };

        public void Show(byte[] bgra, int width, int height)
        {
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
            for (var row = 0; row < height; row++)
            {
                Marshal.Copy(bgra, row * width * 4, data.Scan0 + (row * data.Stride), width * 4);
            }

            bitmap.UnlockBits(data);
            var old = picture.Image;
            picture.Image = bitmap;
            old?.Dispose();

            var center = (((height / 2) * width) + (width / 2)) * 4;
            var gray = bgra[center + 2];
            var correct = gray == 64;
            value.Text = correct ? $"gray {gray}: correct" : $"gray {gray}: WASHED OUT";
            value.ForeColor = correct ? Color.ForestGreen : Color.Firebrick;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool MoveWindow(nint hwnd, int x, int y, int width, int height, bool repaint);
}
