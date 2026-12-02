// Writes the input frames of the equivalence test as 8-bit grey PNG (lossless):
//   frames/dpi-synthetic/   synthetic 720 x 540 dual-Purkinje eye, known pupil/P1/P4 (truth.csv)
//   frames/jorge-left/      the first frames of OpenIris's sample video JorgeLeft.mp4, as OpenIris reads them
//   EquivalenceExport <frames folder> <sample-videos folder>
using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using OpenIris;
using OpenIris.ImageGrabbing;

class Program
{
    const int W = 720, H = 540;

    static void Main(string[] args)
    {
        string root = args[0], videos = args[1];
        var inv = CultureInfo.InvariantCulture;

        var dpi = Directory.CreateDirectory(Path.Combine(root, "dpi-synthetic")).FullName;
        var rng = new Random(1);
        using (var truth = new StreamWriter(Path.Combine(dpi, "truth.csv")))
        {
            truth.WriteLine("frame,pupilX,pupilY,p1X,p1Y,p4X,p4Y");
            for (int f = 0; f < 100; f++)
            {
                double t = f / 500.0;
                var rot = new PointF((float)(40 * Math.Sin(2 * Math.PI * 0.7 * t)), (float)(25 * Math.Sin(2 * Math.PI * 0.45 * t + 1)));
                var pupil = new PointF(360 + rot.X, 270 + rot.Y);
                var p1 = new PointF(360 + 0.5f * rot.X + 5, 270 + 0.5f * rot.Y - 45);
                var p4 = new PointF(360 + 1.0f * rot.X - 5, 270 + 1.0f * rot.Y + 35);
                using var img = Draw(pupil, 70, p1, p4, 40, rng);
                CvInvoke.Imwrite(Path.Combine(dpi, $"frame_{f:D4}.png"), img);
                truth.WriteLine(string.Join(",", f.ToString(inv), pupil.X.ToString("R", inv), pupil.Y.ToString("R", inv),
                    p1.X.ToString("R", inv), p1.Y.ToString("R", inv), p4.X.ToString("R", inv), p4.Y.ToString("R", inv)));
            }
        }

        var jorge = Directory.CreateDirectory(Path.Combine(root, "jorge-left")).FullName;
        using var video = new VideoEye(Eye.Left, Path.Combine(videos, "JorgeLeft.mp4")) { CameraOrientation = CameraOrientation.UprightMirrored };
        for (int f = 0; f < 150; f++)
        {
            using var frame = video.GrabImageEyeFromVideo();
            if (frame is null) break;
            CvInvoke.Imwrite(Path.Combine(jorge, $"frame_{f:D4}.png"), frame.Image);
        }
        Console.WriteLine("Frames written to " + root);
    }

    static Image<Gray, byte> Draw(PointF pupil, float pupilR, PointF p1, PointF p4, double p4Amplitude, Random rng)
    {
        var f = new Image<Gray, float>(W, H, new Gray(120));
        CvInvoke.Circle(f, new Point(360, 270), 260, new MCvScalar(190), -1, LineType.AntiAlias);
        CvInvoke.Circle(f, Point.Round(pupil), 150, new MCvScalar(100), -1, LineType.AntiAlias);
        Disc(f, pupil, pupilR, 15);
        Gauss(f, p4, 1.6, p4Amplitude);
        var noise = new Image<Gray, float>(W, H);
        CvInvoke.Randn(noise, new MCvScalar(0), new MCvScalar(3));
        f = f.Add(noise);
        Disc(f, p1, 6f, 255);
        var b = f.Convert<Gray, byte>();
        f.Dispose(); noise.Dispose();
        return b;
    }

    static void Disc(Image<Gray, float> img, PointF c, float r, float value)
    {
        for (int y = (int)(c.Y - r - 2); y <= (int)(c.Y + r + 2); y++)
            for (int x = (int)(c.X - r - 2); x <= (int)(c.X + r + 2); x++)
            {
                int inside = 0;
                for (int sy = 0; sy < 4; sy++) for (int sx = 0; sx < 4; sx++)
                {
                    double dx = x + (sx + 0.5) / 4 - 0.5 - c.X, dy = y + (sy + 0.5) / 4 - 0.5 - c.Y;
                    if (dx * dx + dy * dy <= r * r) inside++;
                }
                if (inside == 0) continue;
                float a = inside / 16f;
                img.Data[y, x, 0] = img.Data[y, x, 0] * (1 - a) + value * a;
            }
    }

    static void Gauss(Image<Gray, float> img, PointF c, double sigma, double amp)
    {
        int r = (int)Math.Ceiling(4 * sigma);
        for (int y = (int)c.Y - r; y <= (int)c.Y + r; y++)
            for (int x = (int)c.X - r; x <= (int)c.X + r; x++)
            {
                double dx = x - c.X, dy = y - c.Y;
                img.Data[y, x, 0] += (float)(amp * Math.Exp(-(dx * dx + dy * dy) / (2 * sigma * sigma)));
            }
    }
}
