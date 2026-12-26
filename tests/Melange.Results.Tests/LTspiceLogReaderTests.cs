using System.Text;
using Melange.Results.LTspice;

namespace Melange.Results.Tests;

public class LTspiceLogReaderTests
{
    [Fact]
    public void Single_measurements_and_failures()
    {
        var log = LTspiceLogReader.Read(Fixtures.LTspice("meas.log"));

        Assert.Equal(3, log.Measurements.Count);
        Assert.Equal(0.99386292696, log.Measurements.Single(m => m.Name == "vmax").Value);
        var t50 = log.Measurements.Single(m => m.Name == "t50");
        Assert.Equal(0.5, t50.Value);
        Assert.Equal(7.03359638176e-05, t50.At);
        Assert.False(t50.IsComplex);
        Assert.True(log.Measurements.Single(m => m.Name == "never").Failed);
        Assert.Empty(log.Errors);
        Assert.Equal(TimeSpan.FromSeconds(0.027), log.Elapsed);
    }

    [Fact]
    public void Stepped_measurements_and_step_values()
    {
        var log = LTspiceLogReader.Read(Fixtures.LTspice("stepped.log"));

        Assert.Equal([1000.0, 2000, 4000], log.Steps.Select(s => s["r"]));
        Assert.Equal([1, 2, 3], log.Measurements.Select(m => m.Step!.Value));
        Assert.Equal([0.868460893631, 0.633392989635, 0.393729895353], log.Measurements.Select(m => m.Value!.Value));
        Assert.All(log.Measurements, m => Assert.Equal("vmax", m.Name));
    }

    [Fact]
    public void AC_measurements_are_read_as_dB_and_phase()
    {
        var log = LTspiceLogReader.Parse("""
            gain: V(out)=(-6.98970004336dB,-63.4349488229°) at 1000
            corner: V(out)=(-3.0103dB,-45°) AT 159.154943092
            cart: V(out)=(0.5,-0.5)

            Measurement: gain
              step	V(out)	at
                 1	(-0.0424dB,-5.71°)	1000
                 2	(-6.9897dB,-63.43Â°)	1000

            """);

        var gain = log.Measurements.Where(m => m.Name == "gain").ToList();
        Assert.Equal(3, gain.Count);
        Assert.Equal(-6.98970004336, gain[0].Value);
        Assert.Equal(-63.4349488229, gain[0].Phase);
        Assert.Equal(1000, gain[0].At);
        Assert.True(gain[0].IsComplex);
        Assert.Equal([1, 2], gain.Skip(1).Select(m => m.Step!.Value));
        Assert.Equal([-0.0424, -6.9897], gain.Skip(1).Select(m => m.Value!.Value));
        Assert.Equal([-5.71, -63.43], gain.Skip(1).Select(m => m.Phase!.Value));
        Assert.All(gain.Skip(1), m => Assert.Equal(1000, m.At));

        var corner = log.Measurements.Single(m => m.Name == "corner");
        Assert.Equal(159.154943092, corner.At);
        Assert.Equal(-45, corner.Phase);

        var cart = log.Measurements.Single(m => m.Name == "cart");
        Assert.Equal(20 * Math.Log10(Math.Sqrt(0.5)), cart.Value!.Value, 9);
        Assert.Equal(-45, cart.Phase!.Value, 9);
        Assert.Null(cart.At);
    }

    [Fact]
    public void A_stepped_AC_log_from_LTspice_26()
    {
        var log = LTspiceLogReader.Read(Fixtures.LTspice("ac-stepped.log"));

        Assert.Equal([500.0, 1000, 2000], log.Steps.Select(s => s["rv"]));
        var gain = log.Measurements.Where(m => m.Name == "gain").ToList();
        Assert.Equal([-10.3621373824, -16.0722352658, -22.0116125864], gain.Select(m => m.Value!.Value));
        Assert.Equal([-72.3432128486, -80.956938921, -85.4501346909], gain.Select(m => m.Phase!.Value));
        Assert.All(gain, m => Assert.Equal(1000, m.At));

        // FIND frequency gives the frequency as a complex number (dB of it); the crossing is in the at column.
        var corner = log.Measurements.Where(m => m.Name == "corner").ToList();
        Assert.Equal([318.311249402, 159.155470201, 79.5776074907], corner.Select(m => m.At!.Value));
    }

    [Fact]
    public void Located_errors_carry_file_and_line()
    {
        var log = LTspiceLogReader.Read(Fixtures.LTspice("error.log"));

        var error = Assert.Single(log.Errors);
        Assert.Equal(3, error.Line);
        Assert.EndsWith("error.net", error.File, StringComparison.Ordinal);
        Assert.Equal("Expected resistor parameter(s) here.", error.Text);
    }

    [Fact]
    public void The_time_between_two_crossings_is_read()
    {
        // From LTspice 26.2.1: .meas tran rise TRIG V(out) VAL=0.1 RISE=1 TARG V(out) VAL=0.5 RISE=1, and the other way round.
        var log = LTspiceLogReader.Parse("""
            Options:plotwinsize=0
            rise=0.000587621995416 FROM 0.000156058055996 TO 0.000743680051412
            back=-0.000587621995416 FROM 0.000743680051412 TO 0.000156058055996
            av: AVG(V(out))=0.48354585036 FROM 0 TO 0.005
            """);

        Assert.Equal([("rise", 0.000587621995416), ("back", -0.000587621995416), ("av", 0.48354585036)], log.Measurements.Select(m => (m.Name, m.Value!.Value)));
        Assert.All(log.Measurements, m => Assert.Null(m.Step));
    }

    [Theory]
    [InlineData("Limiting rise time to 0.0001.", true, false)]
    [InlineData("Limiting rise time to 0.0001.", false, true)]
    [InlineData("Time step too small", true, true)]
    public void What_a_finished_run_says_about_a_line_is_no_error(string message, bool finished, bool isError)
    {
        var line = @"C:\runs\netlist.net(2): " + message;

        Assert.Equal(isError, Assert.Single(LTspiceLogReader.Parse(line + (finished ? "\n\nTotal elapsed time: 0.073 seconds." : "")).Messages).IsError);
        Assert.Equal(isError, LTspiceLogReader.Classify(line, finished));
    }

    [Fact]
    public void Utf16_logs_from_older_versions_are_decoded()
    {
        var text = File.ReadAllText(Fixtures.LTspice("meas.log"));

        var withoutBom = LTspiceLogReader.Parse(LTspiceLogReader.Decode(Encoding.Unicode.GetBytes(text)));
        var withBom = LTspiceLogReader.Parse(LTspiceLogReader.Decode([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)]));

        Assert.Equal(3, withoutBom.Measurements.Count);
        Assert.Equal(3, withBom.Measurements.Count);
    }

    [Fact]
    public void Located_error_in_a_path_with_parentheses()
    {
        var error = Assert.Single(LTspiceLogReader.Parse(@"C:\Program Files (x86)\LT\Draft1 (2).net(3): Expected resistor parameter(s) here.").Errors);

        Assert.Equal(3, error.Line);
        Assert.Equal(@"C:\Program Files (x86)\LT\Draft1 (2).net", error.File);
    }

    [Fact]
    public void Finished_follows_the_run_time_line()
    {
        Assert.True(LTspiceLogReader.Read(Fixtures.LTspice("tran.log")).Finished);
        Assert.False(LTspiceLogReader.Parse("LTspice 26.2.1 for Windows\nAnalysis: Time step too small; initial timepoint: 1e-9").Finished);
    }

    [Theory]
    [InlineData("WARNING: Less than two connections to node N001.", false)]
    [InlineData("Error: node out has no DC path to ground", true)]
    [InlineData("Analysis: Time step too small; initial timepoint: 1.2e-6", true)]
    [InlineData("Singular matrix: check node out", true)]
    public void Warnings_and_errors(string line, bool isError)
    {
        var message = Assert.Single(LTspiceLogReader.Parse(line).Messages);
        Assert.Equal(isError, message.IsError);
    }
}
