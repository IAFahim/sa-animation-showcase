using System;

namespace ShowcaseHarness.Editor
{
    static class LibraryProbeCoverage
    {
        public static float Time(int sample, int steps, int hz, float duration) =>
            sample == steps ? duration : Math.Min(duration, sample / (float)hz);

        public static bool SameDuration(float source, float baked) =>
            source >= 0f && Finite(source) && baked == source;

        public static bool FiniteErrors(float rotation, float position, float linearRotation, float linearPosition) =>
            Finite(rotation) && Finite(position) && Finite(linearRotation) && Finite(linearPosition);

        public static bool ValidAngleParts(float vectorLength, float scalarMagnitude) =>
            Finite(vectorLength) && Finite(scalarMagnitude) && (vectorLength > 0f || scalarMagnitude > 0f);

        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        public static bool IsComplete(int samples, int steps, float first, float last, float duration) =>
            duration >= 0f && duration < float.PositiveInfinity && samples > 0 && samples == (long)steps + 1 && first == 0f && last == duration;
    }
}
