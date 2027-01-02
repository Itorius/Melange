using Melange.Core;
using Melange.Library.CodeBlocks;

namespace Melange.Library.Tests;

public sealed class CodeBlockTests
{
    private static CodeBlock? Read(string text, params CodeFile[] others) => CodeBlock.Read(new("block.cpp", text), others);

    private static string Pins(CodeBlock block) => string.Join(' ', block.Pins.Select(p => $"{(p.IsOutput ? '>' : '<')}{p.Name}{(p.Width is { } width ? $":{width}" : "")}"));

    [Fact]
    public void The_members_of_the_struct_are_its_pins_and_parameters()
    {
        var block = Read("""
            #include "melange.h"

            struct Helper { Input notAPin; };

            // Regulates a voltage.
            // And more about it.
            struct Pid final : public melange::Block {
                Input clk, reset;  // two at once
                melange::InputBus< 8 > adc;
                /* Input old; */ Output pwm, ready;
                OutputBus<1> one;
            private:
                Parameter gain = 1.5e-3;   // Gain
                Parameter limit{4}, offset = 2 * 3; /* Upper end */
                const char* text = "Input quoted;";
                int n = 1'000;
                void changed() override { Input inside; if (clk) { Output deeper; } }
                struct Nested { Input nested; };
                Input last;
            };
            """)!;

        Assert.Empty(block.Problems);
        Assert.Equal(("Pid", "Regulates a voltage"), (block.Type, block.Description));
        Assert.Equal("<clk <reset <adc:8 >pwm >ready >one:1 <last", Pins(block));
        Assert.Equal(["gain=1.5m (Gain)", "limit= (Upper end)", "offset= (Upper end)"], block.Parameters.Select(p => $"{p.Name}={p.Default} ({p.Description})"));
    }

    [Theory]
    [InlineData("Input a;\n  InputBus<N> b;", 3, "width")]
    [InlineData("Input a;\n  OutputBus<65> b;", 3, "width")]
    [InlineData("Input a;\n\n  Output A;", 4, "Two pins")]
    [InlineData("Input logic_x;", 2, "taken by Melange")]
    [InlineData("Input a[2];", 2, "can't be read")]
    [InlineData("int n;", 1, "has no pins")]
    public void What_cannot_be_a_pin_has_its_line(string members, int line, string message)
    {
        var problem = Assert.Single(Read($"struct B : melange::Block {{\n  {members}\n}};")!.Problems);
        Assert.Equal(line, problem.Line);
        Assert.Contains(message, problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("int main() { }")]
    [InlineData("// struct A : melange::Block { Input a; };")]
    [InlineData("struct A : Other { Input a; };")]
    [InlineData("")]
    public void Other_files_are_no_blocks(string text) => Assert.Null(Read(text));

    [Fact]
    public void The_files_it_includes_go_to_the_compiler_and_Melange_s_own_header_wins()
    {
        var block = Read("#include <vector>\n#include \"parts/a.h\"\n#include \"melange.h\"\nstruct B : melange::Block { Input a; Output q; };",
            new("parts/a.h", "#include \"b.h\"\n#include \"../c.h\""), new("parts/b.h", "b"), new("c.h", "c"), new("unused.h", "u"), new("melange.h", "old"))!;

        var files = block.FilesToCompile();

        Assert.Equal(["block.cpp", "parts/a.h", "parts/b.h", "c.h", "melange.h", "melange_host.h", "melange_entry.cpp"], files.Select(f => f.Name));
        Assert.Equal(CodeBlock.Header, files.Single(f => f.Name == "melange.h").Text);
    }

    [Fact]
    public void The_template_is_a_block()
    {
        var block = Read(CodeBlock.Template("Counter"))!;
        Assert.Empty(block.Problems);
        Assert.Equal(("Counter", "<clk <reset >count:4 >full"), (block.Type, Pins(block)));
        Assert.Equal(new CodeParameter("limit", "10", "How far it counts"), Assert.Single(block.Parameters));
    }

    [Theory]
    [InlineData("a.cpp", true)]
    [InlineData("a.C", true)]
    [InlineData("parts/a.cpp", false)]
    [InlineData("a.h", false)]
    public void Sources_are_at_the_top_of_the_folder(string name, bool isSource) => Assert.Equal(isSource, CodeBlock.IsSourceName(name));
}
