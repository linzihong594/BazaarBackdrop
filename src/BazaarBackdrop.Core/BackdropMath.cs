using System;

namespace System.Runtime.CompilerServices { internal static class IsExternalInit { } }

namespace BazaarBackdrop.Core
{
    public readonly record struct UvRect(float X, float Y, float Width, float Height);

    public static class BackdropMath
    {
        private static float Ratio(float vw, float vh, float tw, float th) =>
            vw > 0 && vh > 0 && tw > 0 && th > 0 ? (float)((double)vw * th / (vh * (double)tw)) : 1;

        public static UvRect ComputeStaticUv(float viewWidth, float viewHeight, float texWidth, float texHeight,
            BackdropFitMode fitMode, StaticMotionMode motion, float phaseSeconds)
        {
            if (fitMode == BackdropFitMode.Contain) return new(0, 0, 1, 1);
            float ratio = Ratio(viewWidth, viewHeight, texWidth, texHeight);
            float zoom = motion switch
            {
                StaticMotionMode.Breathing => 1 + .015f * (1 - MathF.Cos(phaseSeconds * .6f)),
                StaticMotionMode.Parallax => 1.03f,
                _ => 1
            };
            float w = Math.Min(1, ratio) / zoom, h = Math.Min(1, 1 / ratio) / zoom;
            float x = (1 - w) / 2, y = (1 - h) / 2;
            if (motion == StaticMotionMode.Parallax)
            {
                x += .012f * MathF.Sin(phaseSeconds * .32f);
                y += .008f * MathF.Sin(phaseSeconds * .21f);
            }
            return new(Math.Clamp(x, 0, 1 - w), Math.Clamp(y, 0, 1 - h), w, h);
        }

        public static (float ScaleX, float ScaleY) ComputeContainScale(float viewWidth, float viewHeight,
            float texWidth, float texHeight)
        {
            float r = Ratio(viewWidth, viewHeight, texWidth, texHeight);
            return (Math.Min(1, 1 / r), Math.Min(1, r));
        }

        public static (int Width, int Height) ComputeVideoTargetSize(int sourceWidth, int sourceHeight,
            int maxWidth, int maxHeight)
        {
            int w = Math.Max(2, sourceWidth), h = Math.Max(2, sourceHeight);
            double scale = Math.Min(1, Math.Min((double)maxWidth / w, (double)maxHeight / h));
            static int Even(double size, int cap) =>
                Math.Clamp((int)Math.Round(size / 2) * 2, 2, Math.Max(2, cap & ~1));
            return (Even(w * scale, maxWidth), Even(h * scale, maxHeight));
        }
    }
}
