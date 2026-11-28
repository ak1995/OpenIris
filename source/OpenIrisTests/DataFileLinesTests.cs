//-----------------------------------------------------------------------
// <copyright file="DataFileLinesTests.cs">
//     Copyright (c) 2026 Jorge Otero-Millan, University of California, Berkeley.
//     Licensed under the GNU Affero General Public License v3.0. See LICENSE in the repository root.
// </copyright>
//-----------------------------------------------------------------------
namespace OpenIris.Tests
{
    using System;
    using System.Drawing;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using Microsoft.VisualStudio.TestTools.UnitTesting;

    /// <summary>
    /// Checks that the lines of the data files and the values streamed through LSL don't change: the
    /// same frames must give exactly the same text and numbers as in Baselines\data-file-lines.txt.
    /// Run with OPENIRIS_UPDATE_BASELINES=1 to rewrite it after an intended change.
    /// </summary>
    [TestClass]
    public class DataFileLinesTests
    {
        [TestMethod]
        public void LinesAndStreamedValuesDontChange()
        {
            var culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;
            try
            {
                var random = new Random(1);
                var actual = new StringBuilder();
                for (int i = 0; i < 200; i++)
                {
                    var data = RandomFrame(random, i);
                    actual.AppendLine(data.GetStringLine());
                    actual.AppendLine(data.GetCalibratedStringLine());
                    actual.AppendLine(string.Join(" ", data.GetDataArray().Select(v => v.ToString("R"))));
                }

                var baselineFile = Path.Combine(PipelineHarness.SourceFolder, "Baselines", "data-file-lines.txt");
                if (Baseline.UpdateRequested)
                {
                    File.WriteAllText(baselineFile, actual.ToString());
                    Assert.Inconclusive($"Baseline written: {baselineFile}");
                }

                var expected = File.ReadAllLines(baselineFile);
                var lines = actual.ToString().Split(new[] { Environment.NewLine }, StringSplitOptions.None).Take(expected.Length).ToArray();
                for (int i = 0; i < expected.Length; i++)
                {
#if !NETFRAMEWORK
                    // .NET (Core) gives the same values with two differences from .NET Framework, where the baseline
                    // was written. "R" (the streamed values, every third line) is the shortest text that reads back
                    // as the same double, not always 17 digits: those compare by value. And System.Numerics'
                    // Quaternion uses single precision sines (MathF), so the eye and head rotations can differ by one
                    // float rounding step: their gaze, up and forward vectors and the angles computed from them (H, V,
                    // T, roll, pitch, yaw), which now and then changes their last decimal in the data files. Only those
                    // columns get that much room; everything else (the tracking, pupil area, opening...) must be the same.
                    if (expected[i] != lines[i])
                    {
                        var expectedValues = expected[i].Split(' ');
                        var actualValues = lines[i].Split(' ');
                        bool streamed = i % 3 == 2;
                        var columns = (i % 3 == 0 ? EyeTrackerData.GetStringHeader() : i % 3 == 1 ? EyeTrackerData.GetCalibratedStringHeader() : EyeTrackerData.GetStreamedHeader())
                            .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        bool IsVector(int k) => k < columns.Length && System.Text.RegularExpressions.Regex.IsMatch(columns[k], "(Gaze|Up|Forward)[XYZ]$|^(Left|Right)[HVT]$|^Head(Roll|Pitch|Yaw)$");
                        bool Same(int k, string e, string a)
                        {
                            if (e == a) return true;
                            if (!double.TryParse(e, NumberStyles.Float, CultureInfo.InvariantCulture, out var ev) ||
                                !double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var av)) return false;
                            if (streamed && ev.Equals(av)) return true;
                            if (!IsVector(k)) return false;
                            return streamed ? Math.Abs(ev - av) <= 1e-6 * Math.Max(1, Math.Abs(ev)) : Math.Abs(ev - av) <= 1.5e-4;
                        }

                        var different = Enumerable.Range(0, Math.Max(expectedValues.Length, actualValues.Length))
                            .Where(k => k >= expectedValues.Length || k >= actualValues.Length || !Same(k, expectedValues[k], actualValues[k])).ToList();
                        Assert.AreEqual(0, different.Count, $"Line {i + 1} differs: " + string.Join(", ", different.Take(10)
                            .Select(k => $"[{k}] {(k < columns.Length ? columns[k] : "?")} expected {(k < expectedValues.Length ? expectedValues[k] : "none")}, got {(k < actualValues.Length ? actualValues[k] : "none")}")));
                        continue;
                    }
#endif
                    Assert.AreEqual(expected[i], lines[i], $"Line {i + 1} differs.");
                }
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = culture;
            }
        }

        /// <summary>
        /// Values that round to zero are written without a sign, as .NET Framework writes them (".NET Core
        /// keeps the sign of -0"), but infinities, NaN and real negative values keep theirs, in any culture.
        /// </summary>
        [DataTestMethod]
        [DataRow("")]
        [DataRow("de-DE")]
        public void SignOfZeroInfinityAndNaN(string cultureName)
        {
            var culture = Thread.CurrentThread.CurrentCulture;
            Thread.CurrentThread.CurrentCulture = cultureName.Length == 0 ? CultureInfo.InvariantCulture : new CultureInfo(cultureName);
            try
            {
                var format = CultureInfo.CurrentCulture.NumberFormat;
                var data = new EyeTrackerData
                {
                    EyeDataRaw = new EyeCollection<EyeData?>(
                        new EyeData
                        {
                            Pupil = new PupilData(new PointF(float.NegativeInfinity, -0.00001f), new SizeF(-0.0f, float.PositiveInfinity), float.NaN),
                            Iris = new IrisData(new PointF(1, 1), -0.00004f),
                            TorsionAngle = -1.5,
                            CornealReflections = Array.Empty<CornealReflectionData>(),
                        },
                        null),
                };

                var header = EyeTrackerData.GetStringHeader().Split(' ');
                var line = data.GetStringLine().Split(' ');
                string Value(string column) => line[Array.IndexOf(header, column)];

                Assert.AreEqual(format.NegativeInfinitySymbol, Value("LeftPupilX"), "-Infinity keeps its sign.");
                Assert.AreEqual(format.PositiveInfinitySymbol, Value("LeftPupilHeight"));
                Assert.AreEqual(format.NaNSymbol, Value("LeftPupilAngle"));
                var zero = 0.0.ToString("0.0000");
                Assert.AreEqual(zero, Value("LeftPupilY"), "-0.00001 rounds to an unsigned zero.");
                Assert.AreEqual(zero, Value("LeftPupilWidth"), "-0 is written without a sign.");
                Assert.AreEqual(zero, Value("LeftIrisRadius"), "-0.00004 rounds to an unsigned zero.");
                Assert.AreEqual((-1.5).ToString("0.0000"), Value("LeftTorsion"), "Real negative values keep their sign.");
            }
            finally
            {
                Thread.CurrentThread.CurrentCulture = culture;
            }
        }

        /// <summary>
        /// A frame with every field set, and now and then a missing eye, fewer reflections, no
        /// eyelids, NaN or large values.
        /// </summary>
        private static EyeTrackerData RandomFrame(Random random, int i)
        {
            float F(double scale) => random.Next(20) == 0 ? float.NaN : (float)((random.NextDouble() - 0.3) * scale);
            double D(double scale) => random.Next(20) == 0 ? double.NaN : (random.NextDouble() - 0.3) * scale;
            PointF P() => new PointF(F(1000), F(1000));

            EyeData? Eye()
            {
                if (random.Next(10) == 0) return null;
                return new EyeData
                {
                    Timestamp = new ImageEyeTimestamp(D(1e5), (ulong)random.Next(), (ulong)random.Next()) { TimeGrabbed = D(1e4) },
                    Pupil = new PupilData(P(), new SizeF(F(100), F(100)), F(360)),
                    Iris = new IrisData(P(), F(200)),
                    TorsionAngle = D(20),
                    DataQuality = D(100),
                    CornealReflections = Enumerable.Range(0, random.Next(6)).Select(_ => new CornealReflectionData(P(), new SizeF(F(10), F(10)), F(90))).ToArray(),
                    Eyelids = random.Next(4) == 0 ? null : new EyelidData
                    {
                        Upper = Enumerable.Range(0, 4).Select(_ => P()).ToArray(),
                        Lower = Enumerable.Range(0, 4).Select(_ => P()).ToArray(),
                    },
                };
            }

            CalibratedEyeData Calibrated() => new CalibratedEyeData
            {
                HorizontalPosition = D(40), VerticalPosition = D(40), TorsionalPosition = D(10),
                PupilArea = D(1e4), PercentOpening = D(100), DataQuality = D(100),
            };

            return new EyeTrackerData
            {
                EyeDataRaw = new EyeCollection<EyeData?>(Eye(), Eye()),
                EyeDataCalibrated = random.Next(5) == 0 ? null : new EyeCollection<CalibratedEyeData>(Calibrated(), Calibrated()),
                HeadDataRaw = random.Next(5) == 0 ? null : new HeadData
                {
                    AccelerometerX = D(10), AccelerometerY = D(10), AccelerometerZ = D(10),
                    GyroX = D(500), GyroY = D(500), GyroZ = D(500),
                    MagnetometerX = D(1), MagnetometerY = D(1), MagnetometerZ = D(1),
                },
                HeadDataCalibrated = random.Next(5) == 0 ? (CalibratedHeadData?)null : new CalibratedHeadData
                {
                    Roll = D(90), Pitch = D(90), Yaw = D(90),
                    X = D(100), Y = D(100), Z = D(100),
                },
                ExtraData = new ExtraData
                {
                    Int0 = random.Next(-1000, 1000), Int1 = random.Next(), Int2 = i, Int3 = -i,
                    Int4 = random.Next(2), Int5 = random.Next(), Int6 = 0, Int7 = int.MaxValue,
                    Double0 = D(1), Double1 = D(1e6), Double2 = D(1e-3), Double3 = 0,
                    Double4 = D(10), Double5 = D(10), Double6 = D(10), Double7 = D(10),
                },
                TimeProcessed = D(1e4),
            };
        }
    }
}
