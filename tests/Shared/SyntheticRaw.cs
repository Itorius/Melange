using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Melange.Testing;

/// <summary>
/// Writes LTspice-format binary transient raw files of any size (UTF-16 header; float64 time with
/// an adaptive-looking, non-uniform step; float32 vectors), so large-file tests need no committed
/// fixture. The signals: a square clock with fast edges, an RC-filtered copy with noise and a few
/// one-sample spikes, and a sine current.
/// </summary>
public static class SyntheticRaw
{
    public const double ClockPeriod = 1e-6;

    /// <summary>Indices of the one-sample spikes in V(out), for tests that look for them.</summary>
    public static IReadOnlyList<int> Spikes(int points) => [points / 7, points / 3, (points * 5) / 6];

    public static void WriteTransient(string path, int points, int seed = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(points, 2);
        var header = new StringBuilder()
            .Append("Title: * synthetic transient\n")
            .Append("Date: Thu Jan  1 00:00:00 2026\n")
            .Append("Plotname: Transient Analysis\n")
            .Append("Flags: real forward\n")
            .Append("No. Variables: 4\n")
            .Append(CultureInfo.InvariantCulture, $"No. Points: {points,12}\n")
            .Append("Offset:    0.0000000000000000e+00\n")
            .Append("Command: Melange synthetic raw writer\n")
            .Append("Variables:\n")
            .Append("\t0\ttime\ttime\n")
            .Append("\t1\tV(clk)\tvoltage\n")
            .Append("\t2\tV(out)\tvoltage\n")
            .Append("\t3\tI(R1)\tdevice_current\n")
            .Append("Binary:\n");

        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        file.Write(Encoding.Unicode.GetBytes(header.ToString()));

        const int RowSize = 8 + (3 * 4);
        const int RowsPerChunk = 1 << 15;
        var buffer = new byte[RowsPerChunk * RowSize];
        var random = new Random(seed);
        var spikes = Spikes(points).ToHashSet();
        double t = 0, vout = 0;
        for (var start = 0; start < points; start += RowsPerChunk)
        {
            var rows = Math.Min(RowsPerChunk, points - start);
            for (var r = 0; r < rows; r++)
            {
                var i = start + r;
                var phase = (t / ClockPeriod) % 1;
                var clk = phase < 0.5 ? 1.0 : 0.0;
                vout += (clk - vout) * 0.002;
                var noisy = vout + ((random.NextDouble() - 0.5) * 1e-3) + (spikes.Contains(i) ? 0.5 : 0);
                var current = 1e-3 * Math.Sin(2 * Math.PI * t / (ClockPeriod * 50));

                var row = buffer.AsSpan(r * RowSize, RowSize);
                BinaryPrimitives.WriteDoubleLittleEndian(row, t);
                BinaryPrimitives.WriteSingleLittleEndian(row[8..], (float)clk);
                BinaryPrimitives.WriteSingleLittleEndian(row[12..], (float)noisy);
                BinaryPrimitives.WriteSingleLittleEndian(row[16..], (float)current);

                // Small steps around the clock edges, larger ones in between, like SPICE's adaptive step.
                var nearEdge = phase < 0.02 || Math.Abs(phase - 0.5) < 0.02;
                t += ClockPeriod * (nearEdge ? 1e-4 : 1e-3) * (0.5 + random.NextDouble());
            }

            file.Write(buffer, 0, rows * RowSize);
        }
    }
}
