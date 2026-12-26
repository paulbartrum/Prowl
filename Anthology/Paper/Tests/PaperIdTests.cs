// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Globalization;

using Prowl.PaperUI;
using Prowl.Quill;
using Prowl.Vector;

namespace Tests;

public class PaperIdTests
{
    [Fact]
    public void Interpolation_builds_the_same_name_as_a_string()
    {
        string text = "a";
        string? missing = null;
        PaperId nested = $"{text}_b";
        Guid guid = Guid.NewGuid();

        AssertName($"{text}_{3}", $"{text}_{3}");
        AssertName($"{text}{missing}{""}_x", $"{text}{missing}{""}_x");
        AssertName($"{nested}_{-12}_{int.MinValue}", $"a_b_-12_{int.MinValue}");
        AssertName($"{guid}/{guid:N}", $"{guid}/{guid:N}");
        AssertName($"{DayOfWeek.Friday}{'c'}{true}{5L}{{}}", $"{DayOfWeek.Friday}{'c'}{true}{5L}{{}}");
        AssertName($"{7,4}|{7,-4}|{7:000}|{text,3}", $"{7,4}|{7,-4}|{7:000}|{text,3}");
        AssertName($"{text.AsSpan()}{new string('z', 300)}", $"a{new string('z', 300)}");
        AssertName($"{missing}", "");
        AssertName(nested + "_c", "a_b_c");
    }

    [Fact]
    public void Numbers_do_not_depend_on_the_culture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            AssertName($"{1.5f}", "1.5");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Ids_are_equal_when_their_names_are()
    {
        string text = "a";
        PaperId literal = "a_1";
        PaperId composed = $"{text}_{1}";

        Assert.Equal(literal, composed);
        Assert.True(literal == composed);
        Assert.Equal(literal.GetHashCode(), composed.GetHashCode());
        Assert.True(literal != text + "_2");
        Assert.True(new HashSet<PaperId> { literal }.Contains(composed));
        Assert.NotEqual(default, (PaperId)"");
    }

    [Fact]
    public void Names_stay_correct_when_there_are_more_than_the_cache_holds()
    {
        for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < 50_000; i++)
                AssertName($"{"id"}_{i}", "id_" + i);
    }

    [Fact]
    public void An_interpolated_id_is_the_key_of_its_element()
    {
        Paper paper = NewPaper();
        string text = "a";

        paper.BeginFrame(0);
        Assert.Equal("a_1", paper.Box($"{text}_{1}").Handle.Data.Key);
        paper.EndFrame();
    }

    [Fact]
    public void Ids_do_not_depend_on_the_source_line()
    {
        Paper paper = NewPaper();
        PaperId id = "a";

        paper.BeginFrame(0);
        paper.Box("a");
        paper.Box("a");
        paper.Box(id);
        Assert.ThrowsAny<Exception>(() => paper.Box(id));
        Assert.Throws<ArgumentException>(() => paper.Box(default(PaperId)));
        paper.EndFrame();
    }

    private static void AssertName(PaperId id, string expected) => Assert.Equal(expected, id.Name);

    private static Paper NewPaper() => new(new Renderer(), 100, 100, new FontAtlasSettings());

    private sealed class Renderer : ICanvasRenderer
    {
        public void Dispose() { }
        public object CreateTexture(uint width, uint height) => new Int2((int)width, (int)height);
        public Int2 GetTextureSize(object texture) => (Int2)texture;
        public void SetTextureData(object texture, IntRect bounds, byte[] data) { }
        public void RenderCalls(Canvas canvas, IReadOnlyList<DrawCall> drawCalls) { }
    }
}
