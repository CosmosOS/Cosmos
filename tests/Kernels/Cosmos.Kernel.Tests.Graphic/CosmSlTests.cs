using System;
using Cosmos.Kernel.Drivers.Virtio.Display.VirtioGpu;
using Cosmos.Kernel.System.Graphics.CosmSl;
using Cosmos.TestRunner.Framework;

namespace Cosmos.Kernel.Tests.Graphic;

/// <summary>
/// Compile tests for the CosmSl language: the vec4 * mat4 '*' operator,
/// if/else branching, discard, the for/while loops, local arrays, compound
/// assignments and the extra struct forms. Every case parses a source and
/// lowers it through the virgl backend, then inspects the emitted TGSI text
/// for the instructions the feature must produce. The emitter is pure
/// host-side lowering with no device behind it, so the whole set runs on
/// every cell; the virtio-gpu cell additionally exercises the same emitter
/// through the engine's built-in shaders when the cube scene renders.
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

    public static void TestForLoop_Lowering()
    {
        // The loop shape: BGNLOOP over a guarded body, the step after the
        // body, and the guard's else branch breaking out.
        string text = Emit(
            FragmentSource(
                "vec4 result = input.color;\n" +
                "for (float i = 0.0; i < 3.0; i += 1.0) {\n" +
                "    result = result * 0.5;\n" +
                "}\n" +
                "return result;"),
            ShaderStage.Fragment);

        Assert.True(Has(text, "BGNLOOP"), "for should emit TGSI BGNLOOP");
        Assert.True(Has(text, "ENDLOOP"), "for should emit TGSI ENDLOOP");
        Assert.True(Has(text, "SLT"), "the loop condition should lower to SLT");
        Assert.True(Has(text, "IF"), "the loop guard should open an IF");
        Assert.True(Has(text, "ELSE"), "the guard's else branch holds the break");
        Assert.True(Has(text, "BRK"), "the guard's else branch should break");
        Assert.True(Has(text, "ENDIF"), "the loop guard should close with ENDIF");
        Assert.Equal(1, Count(text, "BRK"), "a loop without break statements emits one guard BRK");
    }

    public static void TestWhileLoop_Lowering()
    {
        string text = Emit(
            FragmentSource(
                "float value = input.color.r;\n" +
                "while (value > 0.1) {\n" +
                "    value = value * 0.5;\n" +
                "}\n" +
                "return vec4(value, 0.0, 0.0, 1.0);"),
            ShaderStage.Fragment);

        Assert.True(Has(text, "BGNLOOP"), "while should emit TGSI BGNLOOP");
        Assert.True(Has(text, "ENDLOOP"), "while should emit TGSI ENDLOOP");
        Assert.True(Has(text, "SGT"), "the while condition should lower to SGT");
        Assert.True(Has(text, "BRK"), "the loop guard should break on false");
    }

    public static void TestLoop_Break()
    {
        string text = Emit(
            FragmentSource(
                "vec4 result = input.color;\n" +
                "for (float i = 0.0; i < 4.0; i += 1.0) {\n" +
                "    if (i > 2.0) {\n" +
                "        break;\n" +
                "    }\n" +
                "    result = result * 0.9;\n" +
                "}\n" +
                "return result;"),
            ShaderStage.Fragment);

        Assert.Equal(2, Count(text, "BRK"), "a user break adds one BRK next to the guard's");
    }

    public static void TestLoop_Continue()
    {
        // The continue path runs the step itself before jumping back up.
        string text = Emit(
            FragmentSource(
                "vec4 result = input.color;\n" +
                "for (float i = 0.0; i < 4.0; i += 1.0) {\n" +
                "    if (i == 2.0) {\n" +
                "        continue;\n" +
                "    }\n" +
                "    result = result * 0.5;\n" +
                "}\n" +
                "return result;"),
            ShaderStage.Fragment);

        Assert.Equal(1, Count(text, "BGNLOOP"), "continue needs no extra loop level");
        Assert.Equal(2, Count(text, "ADD"), "the step is emitted before CONT and at the end of the body");
        Assert.True(Has(text, "CONT"), "continue should emit TGSI CONT");
        Assert.Equal(1, Count(text, "CONT"), "one continue statement emits one CONT");
    }

    public static void TestArray_ConstIndex()
    {
        string text = Emit(
            FragmentSource(
                "vec4 taps[4];\n" +
                "taps[0] = input.color;\n" +
                "taps[3] = taps[0] * 0.5;\n" +
                "return taps[3];"),
            ShaderStage.Fragment);

        Assert.True(text.Contains("TEMP[0..3], ARRAY(1)"), "the array should declare as a TGSI ARRAY");
        Assert.True(Has(text, "MOV"), "const index accesses move registers directly");
        Assert.False(Has(text, "ARL"), "const indices must not touch the address register");
    }

    public static void TestArray_DynamicIndex()
    {
        // A runtime index floors into the address register and reads through
        // it, naming the array the index moves through.
        string text = Emit(
            FragmentSource(
                "vec4 taps[4];\n" +
                "taps[0] = input.color;\n" +
                "taps[1] = input.color * 0.9;\n" +
                "float slot = input.color.r;\n" +
                "return taps[slot];"),
            ShaderStage.Fragment);

        Assert.True(text.Contains("ARRAY(1)"), "the array should declare as a TGSI ARRAY");
        Assert.True(Has(text, "ARL"), "a runtime index should emit TGSI ARL");
        Assert.True(text.Contains("DCL ADDR[0]"), "the address register should be declared");
        Assert.True(text.Contains("TEMP[ADDR[0].x](1)"), "the element read should go through the address register");
    }

    public static void TestArray_SwizzleElement()
    {
        string text = Emit(
            FragmentSource(
                "vec4 taps[2];\n" +
                "taps[1] = input.color;\n" +
                "taps[input.color.r].rgb = vec3(0.25, 0.5, 0.75);\n" +
                "return taps[1];"),
            ShaderStage.Fragment);

        Assert.True(text.Contains("TEMP[ADDR[0].x](1).xyz"), "the element write should mask through the address register");
    }

    public static void TestCompoundAssignment()
    {
        // += -= *= /= fold into a plain assignment over the target read
        // back, so the emitter only ever sees the four basic operators.
        string text = Emit(
            FragmentSource(
                "vec4 result = input.color;\n" +
                "result *= 0.5;\n" +
                "result += vec4(0.1, 0.0, 0.0, 0.0);\n" +
                "return result;"),
            ShaderStage.Fragment);

        Assert.Equal(1, Count(text, "MUL"), "*= emits one MUL");
        Assert.Equal(1, Count(text, "ADD"), "+= emits one ADD");
    }

    public static void TestPow_Lowering()
    {
        // pow lowers to the TGSI POW opcode, scalar and componentwise.
        string scalar = Emit(
            FragmentSource("float value = pow(input.color.a, 2.5);"),
            ShaderStage.Fragment);
        Assert.True(Has(scalar, "POW"), "pow(float, float) should lower to POW");

        string vector = Emit(
            FragmentSource("return pow(input.color, vec4(2.0));"),
            ShaderStage.Fragment);
        Assert.True(Has(vector, "POW"), "pow(vec4, vec4) should lower to POW");
    }

    public static void TestCross_Lowering()
    {
        // cross is two multiplies over the rotated swizzles and a subtract.
        string text = Emit(
            FragmentSource("vec3 side = cross(input.color.rgb, vec3(0.0, 1.0, 0.0));"),
            ShaderStage.Fragment);

        Assert.Equal(2, Count(text, "MUL"), "cross should emit one MUL per rotated term");
        Assert.True(Has(text, "SUB"), "cross should subtract the two terms");
        Assert.True(text.Contains(".yzxx"), "the first term should read the yzx rotation");
        Assert.True(text.Contains(".zxyy"), "the second term should read the zxy rotation");
    }

    public static void TestNormalize_Lowering()
    {
        // normalize(v) = v * rsq(dot(v, v)): one dot, one RSQ, one MUL.
        string vec4 = Emit(
            FragmentSource("return normalize(input.color);"),
            ShaderStage.Fragment);
        Assert.True(Has(vec4, "DP4"), "normalize(vec4) should dot through DP4");
        Assert.True(Has(vec4, "RSQ"), "the length inverse should come from RSQ");
        Assert.True(Has(vec4, "MUL"), "the scaled vector should come from a MUL");

        string vec3 = Emit(
            FragmentSource("return vec4(normalize(input.color.rgb), input.color.a);"),
            ShaderStage.Fragment);
        Assert.True(Has(vec3, "DP3"), "normalize(vec3) should dot through DP3");
    }

    public static void TestReflect_Lowering()
    {
        // reflect(i, n) = i - 2 * dot(n, i) * n folds into a MAD over the
        // negated dot product.
        string text = Emit(
            FragmentSource("return vec4(reflect(input.color.rgb, vec3(0.0, 1.0, 0.0)), 1.0);"),
            ShaderStage.Fragment);

        Assert.True(Has(text, "DP3"), "reflect should start with the dot product");
        Assert.True(Has(text, "MUL"), "the -2 multiply scales the dot product");
        Assert.Equal(1, Count(text, "MAD"), "the MAD adds the incident vector back");
    }

    public static void TestStructUniform()
    {
        // A struct uniform lays its fields out as one constant register each,
        // in declaration order, reached like any other member access.
        string text = Emit(
            """
            struct FragmentInput {
                vec4 color;
            };

            struct Light {
                vec4 tint;
                float strength;
            };

            uniform Light u_light;

            vec4 main(FragmentInput input) : SV_TARGET {
                return input.color * u_light.tint * u_light.strength;
            }
            """,
            ShaderStage.Fragment);

        Assert.True(text.Contains("CONST[0][0]"), "the first field should sit in constant register 0");
        Assert.True(text.Contains("CONST[0][1]"), "the second field should sit in constant register 1");
        Assert.Equal(2, Count(text, "MUL"), "both uniform reads multiply the input color");
    }

    public static void TestMultipleInputStructs()
    {
        // Input slots continue across main() parameters, so a second and
        // third struct land after the first one's fields.
        string text = Emit(
            """
            struct FragmentInput {
                vec4 color;
            };

            struct Overlay {
                vec4 tint;
            };

            struct SurfaceData {
                vec2 uv;
            };

            uniform sampler2D u_tex;

            vec4 main(FragmentInput input, Overlay overlay, SurfaceData surface) : SV_TARGET {
                return tex2D(u_tex, surface.uv) * input.color * overlay.tint;
            }
            """,
            ShaderStage.Fragment);

        Assert.True(text.Contains("DCL IN[0], COLOR"), "the first struct's field opens the inputs");
        Assert.True(text.Contains("DCL IN[1], COLOR[1]"), "the second struct's field continues the slots");
        Assert.True(text.Contains("DCL IN[2], TEXCOORD"), "the third struct's field follows");
        Assert.True(Has(text, "TEX"), "the uv member should feed the texture fetch");
    }

    public static void TestStructLocal()
    {
        string text = Emit(
            """
            struct FragmentInput {
                vec4 color;
            };

            struct Pair {
                vec4 first;
                vec4 second;
            };

            vec4 main(FragmentInput input) : SV_TARGET {
                Pair pair;
                pair.first = input.color * 0.5;
                pair.second = pair.first + input.color;
                return pair.second;
            }
            """,
            ShaderStage.Fragment);

        Assert.True(Has(text, "MUL"), "struct members compose like plain vectors");
        Assert.True(Has(text, "ADD"), "the second member reads the first one back");
    }

    public static void TestBreak_OutsideLoop_Rejected()
    {
        bool rejected = false;
        try
        {
            Emit(FragmentSource("break;"), ShaderStage.Fragment);
        }
        catch (CosmSlException)
        {
            rejected = true;
        }

        Assert.True(rejected, "break outside a loop body must be rejected");
    }

    public static void TestArray_WholeAssign_Rejected()
    {
        bool rejected = false;
        try
        {
            Emit(
                FragmentSource(
                    "vec4 taps[2];\n" +
                    "vec4 other[2];\n" +
                    "other[0] = input.color;\n" +
                    "taps = other;\n" +
                    "return taps[0];"),
                ShaderStage.Fragment);
        }
        catch (CosmSlException)
        {
            rejected = true;
        }

        Assert.True(rejected, "whole-array assignment must be rejected");
    }

    public static void TestArray_Initializer_Rejected()
    {
        bool rejected = false;
        try
        {
            Emit(
                FragmentSource(
                    "vec4 taps[2] = input.color;\n" +
                    "return taps[0];"),
                ShaderStage.Fragment);
        }
        catch (CosmSlException)
        {
            rejected = true;
        }

        Assert.True(rejected, "array initializers must be rejected");
    }

    public static void TestCross_NonVec3_Rejected()
    {
        bool rejected = false;
        try
        {
            Emit(FragmentSource("return vec4(cross(input.color.xy, input.color.zw), 0.0, 0.0, 1.0);"), ShaderStage.Fragment);
        }
        catch (CosmSlException)
        {
            rejected = true;
        }

        Assert.True(rejected, "cross on vec2 arguments must be rejected");
    }

    public static void TestNormalize_Scalar_Rejected()
    {
        bool rejected = false;
        try
        {
            Emit(FragmentSource("return vec4(normalize(input.color.a), 0.0, 0.0, 1.0);"), ShaderStage.Fragment);
        }
        catch (CosmSlException)
        {
            rejected = true;
        }

        Assert.True(rejected, "normalize on a scalar must be rejected");
    }

    public static void TestReflect_SizeMismatch_Rejected()
    {
        bool rejected = false;
        try
        {
            Emit(FragmentSource("return vec4(reflect(input.color.rgb, input.color.xy), 0.0, 0.0, 1.0);"), ShaderStage.Fragment);
        }
        catch (CosmSlException)
        {
            rejected = true;
        }

        Assert.True(rejected, "reflect with mismatched vector sizes must be rejected");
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
