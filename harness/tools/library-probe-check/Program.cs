using System;
using ShowcaseHarness.Editor;

const int hz = 240;
foreach (var length in new[] { BitConverter.Int32BitsToSingle(1112291192), 51.5f, 51.401f, 64.01667022705078f, 85f })
{
    Require(LibraryProbeCoverage.SameDuration(length, length), "exact bake duration");
    Require(!LibraryProbeCoverage.SameDuration(length, MathF.BitIncrement(length)), "bake longer by one ULP");
    Require(!LibraryProbeCoverage.SameDuration(length, MathF.BitDecrement(length)), "bake shorter by one ULP");
    var steps = (int)Math.Ceiling(length * hz);
    var first = LibraryProbeCoverage.Time(0, steps, hz, length);
    var last = LibraryProbeCoverage.Time(steps, steps, hz, length);
    Require(BitConverter.SingleToInt32Bits(last) == BitConverter.SingleToInt32Bits(length), "exact endpoint");
    for (var s = 0; s < steps; s++)
        Require(LibraryProbeCoverage.Time(s, steps, hz, length) == Math.Min(length, s / (float)hz), "interior cadence");
    Require(LibraryProbeCoverage.IsComplete(steps + 1, steps, first, last, length), "full comparison");
    Require(!LibraryProbeCoverage.IsComplete(9600, steps, first, 9599f / hz, length), "historical cap");
    Require(!LibraryProbeCoverage.IsComplete(steps, steps, first, last, length), "missed sample");
    Require(!LibraryProbeCoverage.IsComplete(steps + 1, steps, first, 9599f / hz, length), "wrong endpoint");
    Require(!LibraryProbeCoverage.IsComplete(steps + 1, steps, 1f / hz, last, length), "wrong start");
}
Require(LibraryProbeCoverage.SameDuration(0f, -0f), "static clip duration");
foreach (var duration in new[] { -1f, float.NaN, float.PositiveInfinity, float.NegativeInfinity })
    Require(!LibraryProbeCoverage.SameDuration(duration, duration), "invalid matching clocks");
Require(LibraryProbeCoverage.ValidAngleParts(1f, 0f), "half-turn");
Require(LibraryProbeCoverage.ValidAngleParts(0f, 1f), "identity");
Require(!LibraryProbeCoverage.ValidAngleParts(0f, 0f), "undefined zero quaternion");
Require(!LibraryProbeCoverage.ValidAngleParts(float.PositiveInfinity, float.PositiveInfinity), "atan2 hides infinities");
Require(!LibraryProbeCoverage.ValidAngleParts(1f, float.PositiveInfinity), "infinite scalar");
Require(!LibraryProbeCoverage.ValidAngleParts(float.PositiveInfinity, 1f), "infinite vector");
Require(LibraryProbeCoverage.FiniteErrors(0f, float.Epsilon, 90f, float.MaxValue), "finite error magnitudes");
foreach (var invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
{
    Require(!LibraryProbeCoverage.FiniteErrors(invalid, 0f, 0f, 0f), "invalid sampled rotation");
    Require(!LibraryProbeCoverage.FiniteErrors(0f, invalid, 0f, 0f), "invalid sampled position");
    Require(!LibraryProbeCoverage.FiniteErrors(0f, 0f, invalid, 0f), "invalid linear rotation");
    Require(!LibraryProbeCoverage.FiniteErrors(0f, 0f, 0f, invalid), "invalid linear position");
}
Console.WriteLine("PASS: five source durations, matching bake clocks, unchanged interior grid, coverage and non-finite comparison controls.");

static void Require(bool condition, string test)
{
    if (!condition)
        throw new InvalidOperationException(test);
}
