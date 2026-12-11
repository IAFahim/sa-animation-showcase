using System;
using ShowcaseHarness.Editor;

const int hz = 240;
foreach (var length in new[] { BitConverter.Int32BitsToSingle(1112291192), 51.5f, 51.401f, 64.01667022705078f, 85f })
{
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
Console.WriteLine("PASS: five source durations, unchanged interior grid, and incomplete-coverage controls.");

static void Require(bool condition, string test)
{
    if (!condition)
        throw new InvalidOperationException(test);
}
