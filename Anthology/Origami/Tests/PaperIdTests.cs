using Prowl.PaperUI;
using Prowl.PaperUI.LayoutEngine;
using Prowl.Quill;
using Prowl.Scribe;
using Prowl.Vector;

using Xunit;

namespace Prowl.OrigamiUI.Tests;

/// <summary>Widgets identified by a <see cref="PaperId"/>, including ones put together from another ID.</summary>
[Collection(nameof(PopupStateTests))]
public class PaperIdTests : IDisposable
{
    private readonly IDisposable _theme;
    private readonly Paper _paper = new(new NullRenderer(), 800, 600, new FontAtlasSettings());

    public PaperIdTests()
    {
        using var stream = typeof(PaperIdTests).Assembly.GetManifestResourceStream("TestFont.ttf")!;
        OrigamiTheme theme = OrigamiTheme.CreateDefaults();
        theme.Font = new FontFile(stream);
        _theme = Origami.PushTheme(theme);
    }

    public void Dispose() => _theme.Dispose();

    [Fact]
    public void The_parts_of_a_widget_do_not_share_an_id()
    {
        // An element that repeats the ID of a sibling throws. The pointer passes over everything to open the parts that need hovering.
        for (int frame = 0; frame < 60; frame++)
        {
            _paper.PointerPos = new Float2(5 + frame * 7 % 400, frame * 10);
            Frame(() =>
            {
                for (int i = 0; i < 2; i++) Widgets($"w{i}");
            });
        }
    }

    private void Widgets(PaperId id)
    {
        Origami.Button(_paper, $"{id}_button", "Button", () => { }).Show();
        Origami.ButtonGroup(_paper, $"{id}_group", 0, _ => { }).Item("A").Item("B").Show();
        Origami.Label(_paper, $"{id}_label", "Label").Tooltip("Tip").Show();
        Origami.Header(_paper, $"{id}_header", "Header").Underline().Show();
        Origami.Switch(_paper, $"{id}_switch", true, _ => { }).Show();
        Origami.Checkbox(_paper, $"{id}_checkbox", true, _ => { }).Show();
        Origami.Radio(_paper, $"{id}_radio", true, _ => { }).Show();
        Origami.EnumRadioGroup(_paper, $"{id}_radios", DayOfWeek.Friday, _ => { }).Show();
        Origami.TextField(_paper, $"{id}_text", "text", _ => { }).Show();
        Origami.SearchField(_paper, $"{id}_search", "text", _ => { }).Show();
        Origami.PasswordField(_paper, $"{id}_password", "text", _ => { }).Show();
        Origami.TextArea(_paper, $"{id}_area", "text", _ => { }).Show();
        Origami.NumericField(_paper, $"{id}_number", 1f, _ => { }).Show();
        Origami.Float2Field(_paper, $"{id}_float2", default, _ => { }).Show();
        Origami.Float4Field(_paper, $"{id}_float4", default, _ => { }).Show();
        Origami.Slider(_paper, $"{id}_slider", 0.5f, _ => { }, 0f, 1f).Show();
        Origami.RangeSlider(_paper, $"{id}_range", 0.2f, 0.5f, (_, _) => { }, 0f, 1f).Show();
        Origami.ColorField(_paper, $"{id}_color", new Color(1f, 0f, 0f, 1f), _ => { }).Show();
        Origami.DatePicker(_paper, $"{id}_date", new DateTime(2026, 1, 1), _ => { }).Show();
        Origami.EnumDropdown(_paper, $"{id}_dropdown", DayOfWeek.Friday, _ => { }).Show();
        Origami.FlagsDropdown(_paper, $"{id}_flags", FileAccess.ReadWrite, _ => { }).Show();
        Origami.ProgressBar(_paper, $"{id}_progress", 0.5f).Show();
        Origami.Spinner(_paper, $"{id}_spinner").Show();
        Origami.Skeleton(_paper, $"{id}_skeleton").Show();
        Origami.Tabs(_paper, $"{id}_tabs", 0, _ => { }).Tab("One").Tab("Two").Show();
        Origami.Foldout(_paper, $"{id}_foldout", "Foldout").Body(() => Origami.Label(_paper, $"{id}_inner", "Inner").Show());
        Origami.ChatBubble(_paper, $"{id}_chat", p => p.Box("content").Height(10)).Show();
        Origami.ScrollView(_paper, $"{id}_scroll", 100, 50).Body(() => _paper.Box("content").Height(500));
        Origami.PropertyGrid(_paper, $"{id}_grid", new Target(), Config()).Show();
    }

    [Fact]
    public void Composing_a_widgets_id_does_not_allocate()
    {
        PaperId id = "root";
        PaperId[] ready = [.. Enumerable.Range(0, 100).Select(i => (PaperId)("root_" + i))];

        // The widgets themselves allocate, so only the difference counts. Both allocate more until the JIT has optimized
        // the code, which takes longer on a busy machine.
        long made = long.MaxValue, composed = long.MaxValue;
        for (int attempt = 0; attempt < 20 && (attempt == 0 || made != composed); attempt++)
        {
            made = Math.Min(made, Allocated(i => Origami.Label(_paper, ready[i], "").Show()));
            composed = Math.Min(composed, Allocated(i => Origami.Label(_paper, $"{id}_{i}", "").Show()));
        }

        Assert.Equal(made, composed);
    }

    private long Allocated(Action<int> draw)
    {
        long minimum = long.MaxValue;
        for (int frame = 0; frame < 200; frame++)
        {
            Frame(() =>
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 100; i++) draw(i);
                minimum = Math.Min(minimum, GC.GetAllocatedBytesForCurrentThread() - before);
            });
        }

        return minimum;
    }

    [Fact]
    public void A_scroll_view_is_found_by_an_id_composed_elsewhere()
    {
        float offset = 0;
        void Draw() => Origami.ScrollView(_paper, "list_scroll", 100, 100).Body(view =>
        {
            offset = view.ScrollY;
            _paper.Box("content").Height(1000);
        });

        for (int i = 0; i < 100; i++) Frame(Draw);
        PaperId list = "list";
        Origami.ScrollTo($"{list}_scroll", new Float2(0, 250));
        for (int i = 0; i < 100; i++) Frame(Draw);

        Assert.Equal(250, offset, 0.5f);
    }

    [Fact]
    public void A_missing_id_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => Origami.Button(_paper, default, "Button"));
        Assert.Throws<ArgumentNullException>(() => Origami.ScrollTo(default, Float2.Zero));
    }

    private void Frame(Action draw)
    {
        _paper.BeginFrame(1f / 60f);
        Origami.BeginFrame(_paper, 1f / 60f);
        using (_paper.Column("root").Enter()) draw();
        Origami.EndFrame(_paper);
        _paper.EndFrame();
    }

    private static PropertyGridConfig Config()
    {
        var config = new PropertyGridConfig();
        BuiltInFieldDrawers.Register(config.Drawers);
        return config;
    }

    private sealed class Target
    {
        public int Number = 1;
        public string Text = "text";
        public Float3 Vector;
        public List<int> List = [1, 2, 3];
        public Target? Nested;
    }

    private sealed class NullRenderer : ICanvasRenderer
    {
        public void Dispose() { }
        public object CreateTexture(uint w, uint h) => new Int2((int)w, (int)h);
        public Int2 GetTextureSize(object texture) => (Int2)texture;
        public void SetTextureData(object texture, IntRect bounds, byte[] data) { }
        public void RenderCalls(Canvas canvas, IReadOnlyList<DrawCall> calls) { }
    }
}
