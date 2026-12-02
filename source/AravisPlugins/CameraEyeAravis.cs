//-----------------------------------------------------------------------
// <copyright file="CameraEyeAravis.cs">
//     Licensed under the GNU Affero General Public License v3.0. See LICENSE in the repository root.
// </copyright>
//-----------------------------------------------------------------------
namespace OpenIris.Aravis
{
#nullable enable

    using System;
    using System.Diagnostics;
    using System.Drawing;
    using System.Threading;
    using Emgu.CV;
    using Emgu.CV.Structure;
    using OpenIris.ImageGrabbing;

    /// <summary>
    /// A USB3 Vision (or GigE Vision) camera through Aravis, reading a window of the sensor that can move
    /// while the camera runs (Move, Center), so the eye stays in the window.
    /// </summary>
    /// <remarks>
    /// Every frame reports the position of the window it was taken with, from the frame's own header
    /// (ImageEye.Roi, saved in the data file), so a move is exact to the frame even with frames still in
    /// flight. All camera access happens on the grabbing thread: requests from the user interface (move,
    /// center, gain) are queued and applied between frames.
    /// </remarks>
    public sealed class CameraEyeAravis : CameraEye, IMovableImageEyeSource, IVariableExposureImageEyeSource
    {
        private readonly string deviceId;
        private readonly Size roiSize;
        private readonly Point? requestedOffset;
        private readonly double exposureUs;
        private readonly string exposureActiveLine;
        private readonly int bufferCount;

        private IntPtr camera, stream;
        private Features? features;
        private int incX = 4, incY = 2;
        private Size sensorSize;
        private double maxGain;

        // Owned by the grabbing thread.
        private bool firstFrame = true;
        private ulong firstFrameId, lastFrameId, framesGrabbed, framesIncomplete;
        private Point lastRoi;

        // Window position and gain: requested (by any thread, at once) and applied (by the grabbing
        // thread, between frames). Offset and Gain report the requested values, so the settings saved
        // right after a request already have them.
        private readonly object requestLock = new object();
        private Point targetOffset, appliedOffset;
        private double targetGain, appliedGain = double.NaN;
        private bool started;

        // Stop can come from another thread while the grabbing thread waits for a frame.
        private readonly object streamLock = new object();
        private volatile bool stopping;

        /// <summary>Microseconds to wait for a frame before returning to the grabbing loop.</summary>
        private const ulong PopTimeoutUs = 200_000;

        public CameraEyeAravis(Eye whichEye, string deviceId, double frameRate, Size roiSize, Point? offset,
            double gain, double exposureUs, string exposureActiveLine, int bufferCount)
        {
            WhichEye = whichEye;
            this.deviceId = deviceId;
            FrameRate = frameRate;
            FrameSize = roiSize;
            this.roiSize = roiSize;
            requestedOffset = offset;
            targetGain = gain;
            this.exposureUs = exposureUs;
            this.exposureActiveLine = exposureActiveLine;
            this.bufferCount = Math.Max(8, bufferCount);
        }

        /// <summary>Serial number of the camera, once started.</summary>
        public string SerialNumber { get; private set; } = string.Empty;

        /// <summary>Position of the window in the sensor (as requested; applied before the next frame).</summary>
        public Point Offset { get { lock (requestLock) return targetOffset; } }

        /// <summary>Gain in dB (as requested; applied before the next frame).</summary>
        public double Gain { get { lock (requestLock) return targetGain; } }

        public override Size SensorSize => sensorSize.IsEmpty ? FrameSize : sensorSize;

        /// <summary>
        /// Finds a camera: the one with this serial number, or the first one if serialNumber is empty.
        /// Returns the Aravis device id.
        /// </summary>
        public static string FindCamera(string? serialNumber)
        {
            Native.arv_update_device_list();
            var n = Native.arv_get_n_devices();
            if (n == 0) throw new InvalidOperationException("No camera found by Aravis. Check the USB 3 cable, the port (a rear USB 3 port), and that arv-tool-0.8 lists it.");

            var found = string.Empty;
            for (uint i = 0; i < n; i++)
            {
                var id = Native.Str(Native.arv_get_device_id(i)) ?? string.Empty;
                var serial = Native.Str(Native.arv_get_device_serial_nbr(i)) ?? string.Empty;
                Trace.WriteLine($"Aravis camera {i}: {Native.Str(Native.arv_get_device_vendor(i))} {Native.Str(Native.arv_get_device_model(i))}, serial {serial}, id {id}");
                if (string.IsNullOrWhiteSpace(serialNumber) && found.Length == 0) found = id;
                if (!string.IsNullOrWhiteSpace(serialNumber) && SameSerial(serial, serialNumber!)) return id;
            }

            if (found.Length == 0) throw new InvalidOperationException($"No camera with serial number {serialNumber} found ({n} camera(s) connected).");
            return found;
        }

        /// <summary>
        /// Aravis lists FLIR cameras by their serial number in hexadecimal (0160AD04), while the camera's
        /// DeviceSerialNumber, printed on it and saved in the settings, is decimal (23112964).
        /// </summary>
        private static bool SameSerial(string aravisSerial, string wanted)
        {
            if (string.Equals(aravisSerial, wanted, StringComparison.OrdinalIgnoreCase)) return true;
            return ulong.TryParse(aravisSerial, System.Globalization.NumberStyles.HexNumber, null, out var hex) &&
                   ulong.TryParse(wanted, out var dec) && hex == dec;
        }

        public override void Start()
        {
            camera = Native.arv_camera_new(deviceId, out var e);
            Native.Check(e, $"Opening camera {deviceId}");
            features = new Features(Native.arv_camera_get_device(camera));
            var f = features;

            // A camera left running by a program that crashed keeps its settings locked.
            try { f.Execute("AcquisitionStop"); } catch (AravisException) { }

            var model = f.IsAvailable("DeviceModelName") ? f.GetString("DeviceModelName") : "camera";
            SerialNumber = f.IsAvailable("DeviceSerialNumber") ? f.GetString("DeviceSerialNumber") : string.Empty;
            var firmware = f.IsAvailable("DeviceFirmwareVersion") ? f.GetString("DeviceFirmwareVersion") : "?";
            Description = $"{model}, serial {SerialNumber}, firmware {firmware} (Aravis)";

            f.Set("PixelFormat", "Mono8");
            TrySet("BinningHorizontal", 1L);
            TrySet("BinningVertical", 1L);
            TrySetString("TriggerMode", "Off");
            TrySetString("ExposureAuto", "Off");
            TrySetString("GainAuto", "Off");
            if (f.IsAvailable("GammaEnable")) { try { f.Set("GammaEnable", false); } catch (AravisException) { } }

            // The window: a fixed size, anywhere in the sensor.
            f.Set("OffsetX", 0L);
            f.Set("OffsetY", 0L);
            sensorSize = new Size((int)f.GetInteger("WidthMax"), (int)f.GetInteger("HeightMax"));
            var wInc = f.Increment("Width");
            var hInc = f.Increment("Height");
            if (roiSize.Width > sensorSize.Width || roiSize.Height > sensorSize.Height || roiSize.Width % wInc != 0 || roiSize.Height % hInc != 0)
            {
                throw new InvalidOperationException($"The {WhichEye} camera's window can be at most {sensorSize.Width}x{sensorSize.Height} pixels, " +
                    $"with a width that is a multiple of {wInc} and a height that is a multiple of {hInc}, not {roiSize.Width}x{roiSize.Height}.");
            }
            f.Set("Width", (long)roiSize.Width);
            f.Set("Height", (long)roiSize.Height);
            incX = (int)f.Increment("OffsetX");
            incY = (int)f.Increment("OffsetY");

            var start = requestedOffset ?? new Point((sensorSize.Width - roiSize.Width) / 2, (sensorSize.Height - roiSize.Height) / 2);
            lock (requestLock) targetOffset = Fit(start);
            started = true;
            ApplyRequests();

            // Exposure and gain, fixed (no auto): by default as long as the frame rate allows, minus 0.5 ms.
            var exposure = exposureUs > 0 ? exposureUs : 1e6 / FrameRate - 500;
            var (expMin, expMax) = f.FloatBounds("ExposureTime");
            f.Set("ExposureTime", Math.Max(expMin, Math.Min(expMax, exposure)));
            (_, maxGain) = f.FloatBounds("Gain");
            lock (requestLock) targetGain = Math.Max(0, Math.Min(maxGain, targetGain));
            ApplyRequests();

            // Frame rate: free running, from the camera's own clock.
            TrySet("AcquisitionFrameRateEnable", true);
            var (_, maxRate) = f.FloatBounds("AcquisitionFrameRate");
            if (FrameRate > maxRate)
            {
                throw new InvalidOperationException($"The {WhichEye} camera can take at most {Math.Floor(maxRate)} frames per second with a " +
                    $"{roiSize.Width}x{roiSize.Height} window and {f.GetFloat("ExposureTime"):F0} us exposure, not {FrameRate}. Make the window shorter, or the exposure or frame rate lower.");
            }
            f.Set("AcquisitionFrameRate", FrameRate);

            // A pulse for every exposure on a GPIO line, to record each frame on the acquisition clock.
            if (!string.IsNullOrWhiteSpace(exposureActiveLine))
            {
                try
                {
                    f.Set("LineSelector", exposureActiveLine);
                    f.Set("LineMode", "Output");
                    f.Set("LineSource", "ExposureActive");
                    Trace.WriteLine($"Camera {WhichEye}: ExposureActive on {exposureActiveLine}.");
                }
                catch (AravisException ex)
                {
                    Trace.WriteLine($"WARNING: camera {WhichEye}: couldn't put ExposureActive on {exposureActiveLine}: {ex.Message}");
                }
            }

            // Buffers: the image is copied out of each one, so it can go straight back to the stream.
            stream = Native.arv_camera_create_stream(camera, IntPtr.Zero, IntPtr.Zero, out e);
            Native.Check(e, "Creating the stream");
            var payload = Native.arv_camera_get_payload(camera, out e);
            Native.Check(e, "Payload size");
            for (var i = 0; i < bufferCount; i++)
            {
                Native.arv_stream_push_buffer(stream, Native.arv_buffer_new_allocate((UIntPtr)payload));
            }

            firstFrame = true;
            framesGrabbed = framesIncomplete = 0;
            stopping = false;
            Native.arv_camera_start_acquisition(camera, out e);
            Native.Check(e, "Starting acquisition");

            Trace.WriteLine($"Camera {WhichEye}: {Description}; window {roiSize.Width}x{roiSize.Height} at {Offset} of {sensorSize.Width}x{sensorSize.Height}; " +
                $"{FrameRate} Hz; exposure {f.GetFloat("ExposureTime"):F0} us; gain {Gain:F1} dB; {bufferCount} buffers.");
        }

        public override void Stop()
        {
            stopping = true;
            lock (streamLock)
            {
                if (camera != IntPtr.Zero)
                {
                    Native.arv_camera_stop_acquisition(camera, out var e);
                    if (e != IntPtr.Zero) Native.g_error_free(e);
                }

                if (stream != IntPtr.Zero) { Native.g_object_unref(stream); stream = IntPtr.Zero; }
                if (camera != IntPtr.Zero) { Native.g_object_unref(camera); camera = IntPtr.Zero; }
                features = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            Stop();
            base.Dispose(disposing);
        }

        protected override ImageEye? GrabImageFromCamera()
        {
            lock (streamLock)
            {
                if (stopping || stream == IntPtr.Zero)
                {
                    Thread.Sleep(1);
                    return null;
                }

                ApplyRequests();

                var buffer = Native.arv_stream_timeout_pop_buffer(stream, PopTimeoutUs);
                if (buffer == IntPtr.Zero) return null;

                try
                {
                    if (Native.arv_buffer_get_status(buffer) != Native.BufferStatusSuccess)
                    {
                        framesIncomplete++;
                        return null;
                    }

                    var frameId = Native.arv_buffer_get_frame_id(buffer);
                    if (firstFrame)
                    {
                        firstFrameId = frameId;
                        firstFrame = false;
                    }
                    lastFrameId = frameId;
                    framesGrabbed++;

                    var width = Native.arv_buffer_get_image_width(buffer);
                    var height = Native.arv_buffer_get_image_height(buffer);
                    var data = Native.arv_buffer_get_image_data(buffer, out var size);
                    if (data == IntPtr.Zero || (ulong)size < (ulong)(width * height))
                    {
                        framesIncomplete++;
                        return null;
                    }

                    var image = new Image<Gray, byte>(width, height);
                    var step = image.MIplImage.WidthStep;
                    unsafe
                    {
                        var src = (byte*)data;
                        var dst = (byte*)image.MIplImage.ImageData;
                        for (var row = 0; row < height; row++)
                        {
                            Buffer.MemoryCopy(src + (long)row * width, dst + (long)row * step, step, width);
                        }
                    }

                    // The window this frame was taken with, from its own header.
                    lastRoi = new Point(Native.arv_buffer_get_image_x(buffer), Native.arv_buffer_get_image_y(buffer));

                    var timestamp = new ImageEyeTimestamp(
                        seconds: Native.arv_buffer_get_timestamp(buffer) / 1e9,
                        frameNumber: frameId - firstFrameId + 1,
                        frameNumberRaw: frameId);

                    return new ImageEye(image, WhichEye, timestamp, null)
                    {
                        Roi = new Rectangle(lastRoi, new Size(width, height)),
                    };
                }
                finally
                {
                    Native.arv_stream_push_buffer(stream, buffer);
                }
            }
        }

        public override object Info
        {
            get
            {
                var expected = firstFrame ? 0 : lastFrameId - firstFrameId + 1;
                return $"[{WhichEye}] {Description}\n"
                    + $"Frame {expected}  grabbed {framesGrabbed}  dropped {expected - framesGrabbed}  incomplete {framesIncomplete}\n"
                    + $"Window {roiSize.Width}x{roiSize.Height} at ({lastRoi.X},{lastRoi.Y}) of {SensorSize.Width}x{SensorSize.Height}  gain {Gain:F1} dB\n";
            }
        }

        /// <summary>
        /// Moves the window so the pupil, at this position in the image OpenIris shows (after the camera
        /// orientation), is in the middle. Ignored without a pupil (NaN, (0,0) or outside the image).
        /// </summary>
        public void Center(PointF center)
        {
            var shown = Shown(roiSize);
            if (float.IsNaN(center.X) || float.IsNaN(center.Y) || (center.X == 0 && center.Y == 0) ||
                center.X < 0 || center.Y < 0 || center.X >= shown.Width || center.Y >= shown.Height)
            {
                Trace.WriteLine($"Camera {WhichEye}: no pupil to center on ({center.X},{center.Y}); window not moved.");
                return;
            }

            var d = ShownToSensor(center.X - shown.Width / 2f, center.Y - shown.Height / 2f);
            lock (requestLock) targetOffset = Fit(new Point(targetOffset.X + d.X, targetOffset.Y + d.Y));
        }

        public void Move(MovementDirection direction)
        {
            // A step of 4 pixels in the image as shown, turned into the sensor's directions.
            var (dx, dy) = direction switch
            {
                MovementDirection.Up => (0, -4),
                MovementDirection.Down => (0, 4),
                MovementDirection.Left => (-4, 0),
                MovementDirection.Right => (4, 0),
                _ => (0, 0),
            };
            var d = ShownToSensor(dx, dy);
            lock (requestLock) targetOffset = Fit(new Point(targetOffset.X + d.X, targetOffset.Y + d.Y));
        }

        public bool IncreaseExposure() => RequestGain(+1);

        public bool ReduceExposure() => RequestGain(-1);

        private bool RequestGain(double step)
        {
            lock (requestLock)
            {
                var next = Math.Max(0, Math.Min(maxGain > 0 ? maxGain : 48, targetGain + step));
                if (next == targetGain) return false;
                targetGain = next;
                return true;
            }
        }

        /// <summary>Applies the requested window position and gain, if changed. Grabbing thread only.</summary>
        private void ApplyRequests()
        {
            if (features is null || !started) return;
            Point o;
            double g;
            lock (requestLock) { o = targetOffset; g = targetGain; }

            if (o != appliedOffset || !offsetApplied)
            {
                features.Set("OffsetX", (long)o.X);
                features.Set("OffsetY", (long)o.Y);
                appliedOffset = o;
                offsetApplied = true;
                Trace.WriteLine($"Camera {WhichEye} window moved to ({o.X},{o.Y}).");
            }

            if (g != appliedGain && !double.IsNaN(g) && maxGain > 0)
            {
                features.Set("Gain", g);
                appliedGain = g;
                Trace.WriteLine($"Camera {WhichEye} gain set to {g:F1} dB.");
            }
        }

        private bool offsetApplied;

        /// <summary>A window position rounded to the camera's steps and kept inside the sensor.</summary>
        private Point Fit(Point wanted)
        {
            if (sensorSize.IsEmpty) return wanted;
            int F(int v, int inc, int max) => Math.Max(0, Math.Min(max - max % inc, (int)Math.Round((double)v / inc) * inc));
            return new Point(F(wanted.X, incX, sensorSize.Width - roiSize.Width), F(wanted.Y, incY, sensorSize.Height - roiSize.Height));
        }

        /// <summary>Size of the image as OpenIris shows it, after the camera orientation.</summary>
        private Size Shown(Size s)
        {
            var o = CameraOrientation;
            var turned = o == CameraOrientation.Rotated90 || o == CameraOrientation.Rotated90Mirrored ||
                         o == CameraOrientation.Rotated270 || o == CameraOrientation.Rotated270Mirrored;
            return turned ? new Size(s.Height, s.Width) : s;
        }

        /// <summary>
        /// A displacement in the image as shown (after ImageEye.CorrectOrientation) as a displacement on
        /// the sensor.
        /// </summary>
        private Point ShownToSensor(float du, float dv)
        {
            var (x, y) = CameraOrientation switch
            {
                CameraOrientation.Upright => (du, dv),
                CameraOrientation.UprightMirrored => (-du, dv),
                CameraOrientation.Rotated180 => (-du, -dv),
                CameraOrientation.Rotated180Mirrored => (du, -dv),
                CameraOrientation.Rotated90 => (dv, -du),
                CameraOrientation.Rotated90Mirrored => (dv, du),
                CameraOrientation.Rotated270 => (-dv, du),
                CameraOrientation.Rotated270Mirrored => (-dv, -du),
                _ => (du, dv),
            };
            return new Point((int)Math.Round(x), (int)Math.Round(y));
        }

        private void TrySet(string name, long value)
        {
            if (features is null || !features.IsAvailable(name)) return;
            try { features.Set(name, value); } catch (AravisException ex) { Trace.WriteLine($"Camera {WhichEye}: {ex.Message}"); }
        }

        private void TrySet(string name, bool value)
        {
            if (features is null || !features.IsAvailable(name)) return;
            try { features.Set(name, value); } catch (AravisException ex) { Trace.WriteLine($"Camera {WhichEye}: {ex.Message}"); }
        }

        private void TrySetString(string name, string value)
        {
            if (features is null || !features.IsAvailable(name)) return;
            if (!features.TrySet(name, value, out var why)) Trace.WriteLine($"Camera {WhichEye}: {why}");
        }
    }
}
