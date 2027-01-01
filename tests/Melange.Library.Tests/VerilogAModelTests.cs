using Melange.Library.VerilogA;

namespace Melange.Library.Tests;

public class VerilogAModelTests
{
    [Theory]
    [InlineData("resistor", "melange_resistor")]
    [InlineData("DIODE", "melange_DIODE")]
    [InlineData("bsim4", "melange_bsim4")]
    [InlineData("gain", "melange_gain")]
    [InlineData("bsimcmg_va", "bsimcmg_va")]
    public void A_module_named_like_something_of_ngspice_gets_another_name(string module, string name)
    {
        var model = VerilogAModel.FromSource(module, [new("m.va", $"// module {module}\n/* module\n {module} */ module {module}(a, b);\nendmodule // {module} module")]);

        Assert.Equal(name, model.NetlistName);
        Assert.Equal($"// module {module}\n/* module\n {module} */ module {name}(a, b);\nendmodule // {module} module", model.FilesToCompile().Single().Text);
    }

    [Fact]
    public void The_hash_follows_the_content_and_not_the_line_ends()
    {
        static string Hash(params VerilogAFile[] files) => VerilogAModel.FromSource("m", [.. files]).Hash;

        Assert.Equal(Hash(new VerilogAFile("m.va", "a\nb")), Hash(new VerilogAFile("m.va", "a\r\nb")));
        Assert.NotEqual(Hash(new VerilogAFile("m.va", "a\nb")), Hash(new VerilogAFile("m.va", "a\nc")));
        Assert.NotEqual(Hash(new VerilogAFile("m.va", "a"), new VerilogAFile("n.va", "b")), Hash(new VerilogAFile("m.va", "ab"), new VerilogAFile("n.va", "")));
    }

    [Theory]
    [InlineData("m.va", true)]
    [InlineData("sub folder/m.va", true)]
    [InlineData("", false)]
    [InlineData("../m.va", false)]
    [InlineData("a/../../m.va", false)]
    [InlineData("/m.va", false)]
    [InlineData("a//m.va", false)]
    [InlineData("C:/m.va", false)]
    [InlineData("a\\m.va", false)]
    [InlineData("nul.va", false)]
    [InlineData("m.va.", false)]
    [InlineData("a\nb", false)]
    public void Source_files_stay_in_the_folder_of_the_model(string name, bool isGood)
    {
        Assert.Equal(isGood, VerilogAModel.IsFileName(name));
        if (!isGood)
        {
            Assert.Throws<ArgumentException>(() => VerilogAModel.FromSource("m", [new(name, "")]));
        }
    }

    [Fact]
    public void A_model_that_can_be_read_again_keeps_what_the_part_has()
    {
        var changed = VerilogAModel.FromSource("m", [new("m.va", "new")]);
        var model = VerilogAModel.FromSource("m", [new("m.va", "old")]) with { InstanceParameters = ["w"], Reload = () => changed };

        Assert.Equal(changed.Hash, model.Current().Hash);
        Assert.Contains("W", model.Current().InstanceParameters);
        var gone = model with { Reload = () => null };
        Assert.Same(gone, gone.Current());
    }
}
