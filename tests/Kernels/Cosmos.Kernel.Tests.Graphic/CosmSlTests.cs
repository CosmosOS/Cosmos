using System;
using Cosmos.Kernel.Drivers.Virtio.Display.VirtioGpu;
using Cosmos.Kernel.System.Graphics.CosmSl;
using Cosmos.TestRunner.Framework;

namespace Cosmos.Kernel.Tests.Graphic;

/// <summary>
/// Compile tests for the CosmSl language: the vec4 * mat4 '*' operator,
/// if/else branching and discard. Every case parses a source and lowers it
/// through the virgl backend, then inspects the emitted TGSI text for the
/// instructions the feature must produce. The emitter is pure host-side
/// lowering with no device behind it, so the whole set runs on every cell;
/// the virtio-gpu cell additionally exercises the same emitter through the
/// engine's built-in shaders when the cube scene renders.
/// </summary>
public static class CosmSlTests
{
    /// <summary>Tests TGSI text for an instruction mnemonic at line start.</summary>
    private static bool Has(string text, string mnemonic)
    {
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.TrimStart();
            int colon = trimmed.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            string body = trimmed[(colon + 1)..].TrimStart();
            if (body.StartsWith(mnemonic, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Parses and lowers a source through the virgl backend.</summary>
    private static string Emit(string source, ShaderStage stage)
    {
        ShaderProgramNode ast = CosmCompiler.Parse(source);
        TgsiShader shader = TgsiEmitter.Emit(ast, stage);
        return shader.Text;
    }

    // Vertex shaders over one mat4 uniform; POSITION_EXPRESSION takes the
    // expression under test so every operator form shares one layout.
    private static string VertexSource(string positionExpression) =>
        """
        struct VertexInput {
            vec4 position : POSITION;
            vec4 color : COLOR;
        };

        struct VertexOutput {
            vec4 position : SV_POSITION;
            vec4 color : COLOR;
        };

        uniform mat4 u_mvp;

        VertexOutput main(VertexInput input) {
            VertexOutput output;
            output.position = POSITION_EXPRESSION;
            output.color = input.color;
            return output;
        }
        """.Replace("POSITION_EXPRESSION", positionExpression);

    // Fragment shaders with one interpolated color; BODY takes the
    // statement body under test.
    private static string FragmentSource(string body) =>
        """
        struct FragmentInput {
            vec4 color;
        };

        vec4 main(FragmentInput input) : SV_TARGET {
            BODY
            return input.color;
        }
        """.Replace("BODY", body);

    public static void TestVec4TimesMat4_Operator()
    {
        // The vector on the left of '*' lowers as a row-vector product: a
        // MAD chain over the matrix rows, one instruction per row.
        string text = Emit(VertexSource("input.position * u_mvp"), ShaderStage.Vertex);
        Assert.True(Has(text, "MUL"), "vec4 * mat4 should start with a MUL of the first row");
        Assert.Equal(3, Count(text, "MAD"), "vec4 * mat4 should accumulate three MAD rows");
        Assert.False(Has(text, "DP4"), "vec4 * mat4 must not lower as a DP4 chain");
    }

    public static void TestMul_Vec4TimesMat4()
    {
        // mul(vector, matrix) is the same row-vector product through the
        // intrinsic form.
        string text = Emit(VertexSource("mul(input.position, u_mvp)"), ShaderStage.Vertex);
        Assert.True(Has(text, "MUL"), "mul(vec4, mat4) should start with a MUL of the first row");
        Assert.Equal(3, Count(text, "MAD"), "mul(vec4, mat4) should accumulate three MAD rows");
    }

    public static void TestMat4TimesVec4_Unchanged()
    {
        // The pre-existing matrix-on-the-left form keeps its DP4 chain, one
        // dot product per output component.
        string text = Emit(VertexSource("mul(u_mvp, input.position)"), ShaderStage.Vertex);
        Assert.Equal(4, Count(text, "DP4"), "mul(mat4, vec4) should emit one DP4 per component");
        Assert.False(Has(text, "MAD"), "mul(mat4, vec4) must not use MAD accumulation");
    }

    public static void TestIfElse_Branching()
    {
        string text = Emit(
            FragmentSource("if (input.color.a > 0.5) { return vec4(1.0, 0.0, 0.0, 1.0); } else { return vec4(0.0, 1.0, 0.0, 1.0); }"),
            ShaderStage.Fragment);

        Assert.True(Has(text, "SGT"), "the > comparison should lower to SGT");
        Assert.True(Has(text, "IF"), "if should emit TGSI IF");
        Assert.True(Has(text, "ELSE"), "else should emit TGSI ELSE");
        Assert.True(Has(text, "ENDIF"), "the branch should close with TGSI ENDIF");
    }

    public static void TestElseIf_Chain()
    {
        string text = Emit(
            FragmentSource(
                "if (input.color.a > 0.66) { return vec4(1.0, 0.0, 0.0, 1.0); } " +
                "else if (input.color.a > 0.33) { return vec4(0.0, 1.0, 0.0, 1.0); } " +
                "else { return vec4(0.0, 0.0, 1.0, 1.0); }"),
            ShaderStage.Fragment);

        Assert.Equal(2, Count(text, "IF"), "an else-if chain nests one IF per condition");
        Assert.Equal(2, Count(text, "ELSE"), "each nesting level gets its own ELSE");
        Assert.Equal(2, Count(text, "ENDIF"), "each nested if closes with its own ENDIF");
    }

    public static void TestDiscard_Fragment()
    {
        string conditional = Emit(
            FragmentSource("if (input.color.a < 0.25) { discard; }"),
            ShaderStage.Fragment);
        Assert.True(Has(conditional, "SLT"), "the discard guard should lower to SLT");
        Assert.True(Has(conditional, "KILL"), "discard should emit TGSI KILL inside the branch");

        string unconditional = Emit(
            FragmentSource("discard;"),
            ShaderStage.Fragment);
        Assert.True(Has(unconditional, "KILL"), "a bare discard emits KILL");
    }

    public static void TestDiscard_Vertex_Rejected()
    {
        bool rejected = false;
        try
        {
            Emit(
                """
                struct VertexInput {
                    vec4 position : POSITION;
                };

                struct VertexOutput {
                    vec4 position : SV_POSITION;
                };

                VertexOutput main(VertexInput input) {
                    discard;
                    VertexOutput output;
                    output.position = input.position;
                    return output;
                }
                """,
                ShaderStage.Vertex);
        }
        catch (CosmSlException)
        {
            rejected = true;
        }

        Assert.True(rejected, "discard in a vertex shader must be rejected");
    }

    public static void TestComparison_Operators()
    {
        // Every relational/equality operator branches the same way; the
        // opcode column is what tells them apart in the emitted text.
        (string op, string opcode)[] cases =
        [
            ("<", "SLT"),
            (">", "SGT"),
            ("<=", "SLE"),
            (">=", "SGE"),
            ("==", "SEQ"),
            ("!=", "SNE"),
        ];

        foreach ((string op, string opcode) in cases)
        {
            string text = Emit(
                FragmentSource($"if (input.color.a {op} 0.5) {{ discard; }}"),
                ShaderStage.Fragment);

            Assert.True(Has(text, opcode), $"the {op} comparison should lower to {opcode}");
            Assert.True(Has(text, "IF"), $"the {op} comparison should feed an IF");
        }
    }

    /// <summary>Counts lines whose instruction mnemonic equals the given one.</summary>
    private static int Count(string text, string mnemonic)
    {
        int count = 0;
        foreach (string line in text.Split('\n'))
        {
            string trimmed = line.TrimStart();
            int colon = trimmed.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            string body = trimmed[(colon + 1)..].TrimStart();
            int space = body.IndexOf(' ');
            string head = space < 0 ? body : body[..space];
            if (head == mnemonic)
            {
                count++;
            }
        }

        return count;
    }
}
