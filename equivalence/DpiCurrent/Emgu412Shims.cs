// Same as OpenIrisDPI/linux/LinuxShims.cs: the plugin was written for EmguCV 4.1; the current original OpenIris uses
// EmguCV 4.12. Kept here so the plugin sources stay unchanged.

// Two "using" lines name namespaces that the plugin doesn't use and that aren't in the Linux build:
// Emgu.CV.Cvb (cvBlob, dropped from newer EmguCV) and OpenIris.UI (the Windows Forms user interface).
namespace OpenIris.UI { }

namespace Emgu.CV.Cvb
{
    using Emgu.CV.CvEnum;

    // EmguCV 4.1's ElementShape is MorphShapes in newer versions (same values). The plugin files import this
    // namespace, so ElementShape.Rectangle etc. resolve here.
    internal static class ElementShape
    {
        public const MorphShapes Rectangle = MorphShapes.Rectangle;
        public const MorphShapes Cross = MorphShapes.Cross;
        public const MorphShapes Ellipse = MorphShapes.Ellipse;
    }
}
