// OpenIris equivalence harness: one tracking pipeline, a folder of PNG frames (lossless, identical input on every
// platform), every output value written at full precision (float: G9, double: G17, both exact round trips).
//
//   OpenIrisEquivalence <pipeline> <frames folder> <output.csv> [--plugin <dll>] [Setting=value ...]
//   OpenIrisEquivalence --decode <video> <output folder> <frames>   the video as this OpenIris reads it, as PNG
//
// <pipeline> is the class name without "EyeTrackingPipeline": JOM, SimpleCentroid, DPI ...
// The calibration's reference is the first frame, processed by a separate instance of the pipeline, as in
// OpenIris's own regression tests (PipelineHarness). Settings are set by property name (MmPerPix=0.075 ...).
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Emgu.CV;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using OpenIris;

static class Program
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static int Main(string[] args)
    {
        if (args[0] == "--decode")
        {
            Directory.CreateDirectory(args[2]);
            using var video = new OpenIris.ImageGrabbing.VideoEye(Eye.Left, args[1]) { CameraOrientation = OpenIris.ImageGrabbing.CameraOrientation.UprightMirrored };
            int n = int.Parse(args[3], Inv), k = 0;
            for (; k < n; k++)
            {
                using var frame = video.GrabImageEyeFromVideo();
                if (frame is null) break;
                CvInvoke.Imwrite(Path.Combine(args[2], $"frame_{k:D4}.png"), frame.Image);
            }
            Console.WriteLine($"{k} frames of {args[1]} -> {args[2]}");
            return 0;
        }

        string name = args[0], folder = args[1], output = args[2];
        Assembly asm = typeof(EyeTrackingPipelineBase).Assembly;
        var settingArgs = args.Skip(3).ToList();
        int p = settingArgs.IndexOf("--plugin");
        if (p >= 0) { asm = Assembly.LoadFrom(Path.GetFullPath(settingArgs[p + 1])); settingArgs.RemoveRange(p, 2); }

        var pipelineType = asm.GetType("OpenIris.EyeTrackingPipeline" + name) ?? throw new Exception("No pipeline " + name);
        // The settings class, as OpenIris finds it: from the pipeline's PluginDescription attribute.
        var settingsType = pipelineType.GetCustomAttributes(false)
            .Where(a => a.GetType().Name == "PluginDescriptionAttribute")
            .SelectMany(a => a.GetType().GetProperties().Where(pr => pr.PropertyType == typeof(Type)).Select(pr => (Type?)pr.GetValue(a)))
            .FirstOrDefault(t => t != null && typeof(EyeTrackingPipelineSettings).IsAssignableFrom(t))
            ?? throw new Exception("No settings type for " + name);

        var files = Directory.GetFiles(folder, "frame_*.png").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        var frames = files.Select((f, i) => Load(f, i)).ToArray();

        EyeTrackingPipelineBase Create()
        {
            var settings = (EyeTrackingPipelineSettings)Activator.CreateInstance(settingsType)!;
            foreach (var kv in settingArgs)
            {
                var parts = kv.Split(new[] { '=' }, 2);
                var prop = settingsType.GetProperty(parts[0]);
                if (prop is null) { Console.Error.WriteLine("No setting " + parts[0] + " in this version; ignored"); continue; }
                var type = prop.PropertyType;
                object value = type.IsEnum ? Enum.Parse(type, parts[1]) : Convert.ChangeType(parts[1], type, Inv);
                prop.SetValue(settings, value);
            }
            var pipeline = (EyeTrackingPipelineBase)Activator.CreateInstance(pipelineType, nonPublic: true)!;   // JOM's is private (MEF uses it)
            Set(pipeline, "Name", name);
            Set(pipeline, "WhichEye", Eye.Left);
            Set(pipeline, "Settings", settings);
            return pipeline;
        }

        var calibration = new EyeCalibration(Eye.Left);
        using (var refPipeline = Create())
        {
            var (refData, refTorsion) = refPipeline.Process(frames[0], calibration);
            calibration.SetReference(new ImageEye(frames[0].Image, Eye.Left, frames[0].TimeStamp, null) { EyeData = refData, ImageTorsion = refTorsion });
        }

        using var pipe = Create();
        using var w = new StreamWriter(output);
        w.WriteLine("frame,result,pupilX,pupilY,pupilW,pupilH,pupilAngle,irisX,irisY,irisR,torsion,quality,nCR," +
                    "cr1X,cr1Y,cr1W,cr1H,cr2X,cr2Y,cr2W,cr2H,cr3X,cr3Y,cr3W,cr3H,cr4X,cr4Y,cr4W,cr4H");
        for (int i = 0; i < frames.Length; i++)
        {
            string line;
            try
            {
                var (d, t) = pipe.Process(frames[i], calibration);
                t?.Dispose();
                var crs = d.CornealReflections ?? new CornealReflectionData[0];
                var cols = new System.Collections.Generic.List<string>
                {
                    i.ToString(Inv), d.ProcessFrameResult.ToString(),
                    F(d.Pupil.Center.X), F(d.Pupil.Center.Y), F(d.Pupil.Size.Width), F(d.Pupil.Size.Height), F(d.Pupil.Angle),
                    F(d.Iris.Center.X), F(d.Iris.Center.Y), F(d.Iris.Radius), D(d.TorsionAngle), D(d.DataQuality),
                    crs.Length.ToString(Inv),
                };
                for (int k = 0; k < 4; k++)
                    cols.AddRange(k < crs.Length
                        ? new[] { F(crs[k].Center.X), F(crs[k].Center.Y), F(crs[k].Size.Width), F(crs[k].Size.Height) }
                        : new[] { "", "", "", "" });
                line = string.Join(",", cols);
            }
            catch (Exception ex)
            {
                line = i.ToString(Inv) + ",ERROR " + ex.GetType().Name + ": " + ex.Message.Replace(",", ";").Replace("\n", " ");
            }
            w.WriteLine(line);
        }
        Console.WriteLine($"{name}: {frames.Length} frames from {folder} -> {output}");
        return 0;
    }

    static ImageEye Load(string file, int i)
    {
        var mat = CvInvoke.Imread(file, ImreadModes.Grayscale);
        var image = mat.ToImage<Gray, byte>();
        mat.Dispose();
        return new ImageEye(image, Eye.Left, new ImageEyeTimestamp(i / 100.0, (ulong)i, (ulong)i), null);
    }

    // Private setters of EyeTrackingPipelineBase (EyeTrackingPipelineBase.Create sets them the same way).
    static void Set(object o, string property, object value) =>
        typeof(EyeTrackingPipelineBase).GetProperty(property)!.GetSetMethod(true)!.Invoke(o, new[] { value });

    static string F(float v) => v.ToString("G9", Inv);
    static string F(double v) => v.ToString("G17", Inv);
    static string D(double v) => v.ToString("G17", Inv);
}
