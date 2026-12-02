//-----------------------------------------------------------------------
// <copyright file="EyeTrackingSystemAravis.cs">
//     Licensed under the GNU Affero General Public License v3.0. See LICENSE in the repository root.
// </copyright>
//-----------------------------------------------------------------------
namespace OpenIris.Aravis
{
#nullable enable

    using System;
    using System.ComponentModel;
    using System.ComponentModel.Composition;
    using System.Drawing;
    using OpenIris.ImageGrabbing;

    /// <summary>
    /// One camera, one eye, through Aravis (Linux). The camera reads a window of the sensor that the arrow
    /// pad and Center eyes move; its position and the gain are saved in the settings.
    /// </summary>
    [Export(typeof(EyeTrackingSystemBase)), PluginDescriptionEyeTrackingSystem("Aravis Single Camera", typeof(EyeTrackingSystemSettingsAravis), VideoEyeConfiguration.OneVideo)]
    public sealed class EyeTrackingSystemAravis : EyeTrackingSystemBase
    {
        private CameraEyeAravis? camera;

        protected override EyeCollection<CameraEye?>? CreateAndStartCameras()
        {
            var settings = (EyeTrackingSystemSettingsAravis)Settings;
            if (settings.Eye == Eye.Both)
            {
                throw new InvalidOperationException("Aravis Single Camera tracks one eye: set Eye to Left or Right.");
            }

            try
            {
                var id = CameraEyeAravis.FindCamera(settings.CameraSerialNumber);
                camera = new CameraEyeAravis(
                    whichEye: settings.Eye,
                    deviceId: id,
                    frameRate: settings.FrameRate,
                    roiSize: new Size(settings.WindowWidth, settings.WindowHeight),
                    offset: settings.WindowX >= 0 && settings.WindowY >= 0 ? new Point(settings.WindowX, settings.WindowY) : (Point?)null,
                    gain: settings.Gain,
                    exposureUs: settings.ExposureTime,
                    exposureActiveLine: settings.ExposureActiveLine,
                    bufferCount: MaxFramesInBuffers + 20);
                camera.Start();
                settings.CameraSerialNumber = camera.SerialNumber;
                SaveCameraMove();
            }
            catch (Exception ex)
            {
                camera?.Stop();
                camera = null;
                throw new InvalidOperationException("Error starting the Aravis camera. " + ex.Message, ex);
            }

            return settings.Eye == Eye.Left
                ? new EyeCollection<CameraEye?>(camera, null)
                : new EyeCollection<CameraEye?>(null, camera);
        }

        protected override void SaveCameraMove()
        {
            if (camera is null) return;
            var settings = (EyeTrackingSystemSettingsAravis)Settings;
            settings.WindowX = camera.Offset.X;
            settings.WindowY = camera.Offset.Y;
        }

        protected override void SaveCameraExposure()
        {
            if (camera is null) return;
            ((EyeTrackingSystemSettingsAravis)Settings).Gain = camera.Gain;
        }

        public override void Dispose()
        {
            camera?.Stop();
            camera?.Dispose();
            camera = null;
        }
    }

    public class EyeTrackingSystemSettingsAravis : EyeTrackingSystemSettings
    {
        public EyeTrackingSystemSettingsAravis()
        {
            Eye = Eye.Left;
            FrameRate = 240;
        }

        // Not [NeedsRestarting]: the system sets it while starting the camera.
        [Category("Camera"), Description("Serial number of the camera. Empty: the first camera Aravis finds (then filled in).")]
        public string CameraSerialNumber { get => cameraSerialNumber; set => SetProperty(ref cameraSerialNumber, value, nameof(CameraSerialNumber)); }
        private string cameraSerialNumber = string.Empty;

        [Category("Camera"), Description("Width of the window of the sensor read (pixels; a multiple of 4 on the Blackfly S). Narrower windows don't allow faster frame rates; shorter ones do.")]
        [NeedsRestarting]
        public int WindowWidth { get => windowWidth; set => SetProperty(ref windowWidth, value, nameof(WindowWidth)); }
        private int windowWidth = 720;

        [Category("Camera"), Description("Height of the window (pixels; a multiple of 2). On the Blackfly S BFS-U3-16S2M: 540 rows allow about 434 Hz, 1080 about 226 Hz.")]
        [NeedsRestarting]
        public int WindowHeight { get => windowHeight; set => SetProperty(ref windowHeight, value, nameof(WindowHeight)); }
        private int windowHeight = 540;

        [Category("Camera"), Description("Left edge of the window in the sensor. Set by the arrow pad and Center eyes; -1 to center it.")]
        public int WindowX { get => windowX; set => SetProperty(ref windowX, value, nameof(WindowX)); }
        private int windowX = -1;

        [Category("Camera"), Description("Top edge of the window in the sensor. Set by the arrow pad and Center eyes; -1 to center it.")]
        public int WindowY { get => windowY; set => SetProperty(ref windowY, value, nameof(WindowY)); }
        private int windowY = -1;

        [Category("Camera"), Description("Gain (dB). The exposure buttons change it in 1 dB steps.")]
        public double Gain { get => gain; set => SetProperty(ref gain, value, nameof(Gain)); }
        private double gain = 0;

        [Category("Camera"), Description("Exposure time (microseconds). 0: the frame interval minus 0.5 ms. Shorter exposures blur fast eye movements less but need more light.")]
        [NeedsRestarting]
        public double ExposureTime { get => exposureTime; set => SetProperty(ref exposureTime, value, nameof(ExposureTime)); }
        private double exposureTime = 0;

        [Category("Camera"), Description("GPIO line that outputs a pulse during every exposure (ExposureActive), to record frame times on the acquisition clock. Line1 is the Blackfly S opto-isolated output. Empty: none.")]
        [NeedsRestarting]
        public string ExposureActiveLine { get => exposureActiveLine; set => SetProperty(ref exposureActiveLine, value, nameof(ExposureActiveLine)); }
        private string exposureActiveLine = "Line1";
    }
}
