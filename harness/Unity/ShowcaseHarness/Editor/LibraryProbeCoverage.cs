using System;

namespace ShowcaseHarness.Editor
{
    static class LibraryProbeCoverage
    {
        public static float Time(int sample, int steps, int hz, float duration) =>
            sample == steps ? duration : Math.Min(duration, sample / (float)hz);

        public static bool IsComplete(int samples, int steps, float first, float last, float duration) =>
            duration >= 0f && duration < float.PositiveInfinity && samples > 0 && samples == (long)steps + 1 && first == 0f && last == duration;
    }
}
