using System.Text;
using AcidBoy.Client.Skins;

namespace AcidBoy.Tests.Client;

public sealed class SkinParserTests
{
    /// <summary>A small valid skin.json: a portrait layout with every kind of element.</summary>
    internal const string Sample = """
        {
          "format": 1,
          "id": "Test.Skin",
          "name": "Test skin",
          "author": "Tests",
          "colors": { "fill": "#123", "accent": "#C5F802", "background": "#80112233" },
          "portrait": {
            "size": [1000, 2000],
            "background": "portrait.png",
            "screen": [100, 100, 800, 720],
            "elements": [
              { "type": "dpad", "rect": [100, 1200, 300, 300], "image": "dpad.png", "pressed": { "up": "up.png" } },
              { "type": "button", "input": "a", "rect": [750, 1200, 150, 150], "image": "a.png", "pressedImage": "a-down.png", "extend": [10, 10, 10, 10] },
              { "type": "button", "input": "b", "rect": [550, 1300, 150, 150], "label": "B" },
              { "type": "button", "input": "start", "rect": [500, 1700, 150, 50] },
              { "type": "pause", "rect": [880, 20, 100, 100] },
              { "type": "fastForward", "rect": [760, 20, 100, 100], "shape": "rect" },
            ],
          },
        }
        """;

    internal static readonly string[] SampleFiles = ["portrait.png", "dpad.png", "up.png", "a.png", "a-down.png"];

    private static SkinDefinition Parse(string json, Func<string, bool>? exists = null) =>
        SkinParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(json)), exists);

    private static string Error(string json, Func<string, bool>? exists = null) =>
        Assert.Throws<SkinException>(() => Parse(json, exists)).Message;

    [Fact]
    public void A_Valid_Skin_Is_Read()
    {
        var skin = Parse(Sample, SampleFiles.Contains);

        Assert.Equal("test.skin", skin.Id); // ids are lowercase
        Assert.Equal("Test skin", skin.Name);
        Assert.Equal("Tests", skin.Author);
        Assert.Equal(0xFF112233u, skin.Colors.Fill);
        Assert.Equal(0x80112233u, skin.Colors.Background);
        Assert.Null(skin.Colors.Ink);
        Assert.Null(skin.Landscape);

        var layout = skin.Portrait!;
        Assert.Equal((1000f, 2000f), (layout.Width, layout.Height));
        Assert.Equal(SkinAlign.Bottom, layout.Align); // portrait's default
        Assert.True(layout.IntegerScale);
        Assert.Equal(new SkinRect(100, 100, 800, 720), layout.Screen);
        Assert.Equal(6, layout.Elements.Count);

        var dpad = layout.Elements[0];
        Assert.Equal(SkinElementType.DPad, dpad.Type);
        Assert.Equal("up.png", dpad.DirectionImages![SkinDirection.Up]);

        var a = layout.Elements[1];
        Assert.Equal((SkinInput.A, SkinShape.Circle), (a.Input, a.Shape));
        Assert.Equal(new SkinInsets(10, 10, 10, 10), a.Extend);
        Assert.Equal("a-down.png", a.PressedImage);

        Assert.Equal(SkinShape.Pill, layout.Elements[3].Shape); // Start defaults to a pill
        Assert.Equal(SkinShape.Rect, layout.Elements[5].Shape);
        Assert.Equal(SampleFiles.Order(), skin.ImageNames().Order());
    }

    [Fact]
    public void A_Skin_With_One_Layout_Uses_It_For_Both_Orientations()
    {
        var skin = Parse(Sample);
        Assert.Same(skin.Portrait, skin.LayoutFor(landscape: true));
        Assert.Same(skin.Portrait, skin.LayoutFor(landscape: false));
    }

    [Fact]
    public void Missing_Pieces_Are_Named()
    {
        Assert.Contains("id", Error("""{ "portrait": {} }"""));
        Assert.Contains("\"portrait\" or a \"landscape\"", Error("""{ "id": "x" }"""));
        Assert.Contains("size", Error("""{ "id": "x", "portrait": { "screen": [0,0,1,1] } }"""));
        Assert.Contains("screen", Error("""{ "id": "x", "portrait": { "size": [10, 10] } }"""));
        Assert.Contains("pause", Error("""{ "id": "x", "portrait": { "size": [10, 10], "screen": [0,0,1,1] } }"""));
    }

    [Fact]
    public void Wrong_Values_Are_Refused()
    {
        Assert.Contains("JSON", Error("{ not json"));
        Assert.Contains("\"select\"", Error(Sample.Replace("\"input\": \"a\"", "\"input\": \"x\"")));
        Assert.Contains("\"dpad\"", Error(Sample.Replace("\"type\": \"pause\"", "\"type\": \"wheel\"")));
        Assert.Contains("positive", Error(Sample.Replace("[100, 100, 800, 720]", "[100, 100, 0, 720]")));
        Assert.Contains("#RGB", Error(Sample.Replace("#123", "red")));
        Assert.Contains("valid skin id", Error(Sample.Replace("Test.Skin", "../evil")));
        Assert.Contains("more than one", Error(Sample.Replace("\"type\": \"fastForward\"", "\"type\": \"pause\"")));
    }

    [Fact]
    public void A_Newer_Format_Asks_For_A_Newer_App()
    {
        Assert.Contains("newer AcidBoy", Error(Sample.Replace("\"format\": 1", "\"format\": 3")));
    }

    private const string Shoulders =
        """{ "type": "button", "input": "l", "rect": [0, 1000, 200, 80] }, """ +
        """{ "type": "button", "input": "r", "rect": [800, 1000, 200, 80], "shape": "pill" }, { "type": "pause",""";

    [Fact]
    public void Format_2_Packs_Have_Shoulder_Buttons()
    {
        var skin = Parse(Sample.Replace("\"format\": 1", "\"format\": 2").Replace("{ \"type\": \"pause\",", Shoulders));
        Assert.Equal(2, skin.Format);
        var l = Assert.Single(skin.Portrait!.Elements, e => e.Input == SkinInput.L);
        var r = Assert.Single(skin.Portrait!.Elements, e => e.Input == SkinInput.R);
        Assert.Equal(SkinShape.Rect, l.Shape); // the shoulders' default
        Assert.Equal(SkinShape.Pill, r.Shape);
    }

    [Fact]
    public void Shoulder_Buttons_Need_Format_2()
    {
        string format1 = Sample.Replace("{ \"type\": \"pause\",", Shoulders);
        Assert.Contains("\"format\": 2", Error(format1));
        Assert.Contains("\"format\": 2", Error(format1.Replace("\"format\": 1,", ""))); // no format is format 1
        Assert.Contains("\"l\" or \"r\"", Error(Sample.Replace("\"input\": \"a\"", "\"input\": \"x\"")));
    }

    [Fact]
    public void Format_1_Packs_Still_Load()
    {
        Assert.Equal(1, Parse(Sample).Format);
        Assert.Equal(1, Parse(Sample.Replace("\"format\": 1,", "")).Format);
    }

    [Fact]
    public void Images_Must_Be_Inside_The_Pack_And_Exist()
    {
        Assert.Contains("inside the skin", Error(Sample.Replace("\"a.png\"", "\"../a.png\"")));
        Assert.Contains("inside the skin", Error(Sample.Replace("\"a.png\"", "\"/etc/a.png\"")));
        Assert.Contains("inside the skin", Error(Sample.Replace("\"a.png\"", "\"C:/a.png\"")));
        Assert.Contains("PNG", Error(Sample.Replace("\"a.png\"", "\"a.gif\"")));
        Assert.Contains("no file \"a.png\"", Error(Sample, name => name != "a.png"));
    }

    [Theory]
    [InlineData("a.png", "a.png")]
    [InlineData("./img\\a.png", "img/a.png")]
    [InlineData("img/../a.png", null)]
    [InlineData("/a.png", null)]
    [InlineData("", null)]
    public void Paths_Are_Normalized(string path, string? expected) => Assert.Equal(expected, SkinParser.NormalizePath(path));

    [Fact]
    public void Colors_Parse_In_Three_Lengths()
    {
        Assert.Equal(0xFFAABBCCu, SkinParser.ParseColor("#ABC"));
        Assert.Equal(0xFFAABBCCu, SkinParser.ParseColor("#aabbcc"));
        Assert.Equal(0x11AABBCCu, SkinParser.ParseColor("#11AABBCC"));
        Assert.Null(SkinParser.ParseColor("AABBCC"));
        Assert.Null(SkinParser.ParseColor("#GG0000"));
    }
}

public sealed class SkinPlacementTests
{
    private static SkinLayout Layout(float width, float height, SkinAlign align) =>
        new(width, height, new SkinRect(0, 0, width, height / 2), [], align);

    [Fact]
    public void A_Taller_Region_Puts_The_Layout_Where_It_Aligns()
    {
        // 1000x2000 into 500x1200: scale 0.5, 1000 tall, 200 to spare.
        var bottom = SkinPlacement.Fit(Layout(1000, 2000, SkinAlign.Bottom), 500, 1200);
        Assert.Equal((0.5f, 0f, 200f), (bottom.Scale, bottom.OffsetX, bottom.OffsetY));
        Assert.Equal(100f, SkinPlacement.Fit(Layout(1000, 2000, SkinAlign.Center), 500, 1200).OffsetY);
        Assert.Equal(0f, SkinPlacement.Fit(Layout(1000, 2000, SkinAlign.Top), 500, 1200).OffsetY);

        Assert.Equal(new SkinRect(10, 210, 50, 25), bottom.Map(new SkinRect(20, 20, 100, 50)));
        Assert.Equal(new SkinRect(5, 205, 60, 35), bottom.Map(new SkinRect(20, 20, 100, 50), new SkinInsets(10, 10, 10, 10)));
    }

    [Fact]
    public void A_Wider_Region_Centers_The_Layout_Across()
    {
        // 2000x1000 into 2400x500: scale 0.5, 1000 wide, 1400 to spare across.
        var placement = SkinPlacement.Fit(Layout(2000, 1000, SkinAlign.Bottom), 2400, 500);
        Assert.Equal((0.5f, 700f, 0f), (placement.Scale, placement.OffsetX, placement.OffsetY));
    }

    [Fact]
    public void The_Picture_Keeps_Its_Shape_And_Whole_Number_Scales()
    {
        var area = new SkinRect(0, 0, 500, 500);
        var integer = SkinPlacement.FitPicture(area, 160, 144, integerScale: true);
        Assert.Equal(new SkinRect(10, 34, 480, 432), integer); // 3x, centered
        var smooth = SkinPlacement.FitPicture(area, 160, 144, integerScale: false);
        Assert.Equal(500f, smooth.Width);
        Assert.Equal(450f, smooth.Height);
    }
}

public sealed class SkinChoiceTests
{
    [Fact]
    public void The_Most_Specific_Choice_Wins()
    {
        Func<string, bool> all = _ => true;
        Assert.Equal("game", SkinChoice.Resolve("game", "console", "global", all));
        Assert.Equal("console", SkinChoice.Resolve(null, "console", "global", all));
        Assert.Equal("global", SkinChoice.Resolve(null, "", "global", all));
        Assert.Equal(SkinChoice.Default, SkinChoice.Resolve(null, null, null, all));
        Assert.Equal(SkinChoice.Default, SkinChoice.Resolve(SkinChoice.Default, "console", "global", _ => false));
    }

    [Fact]
    public void A_Deleted_Skin_Falls_Through()
    {
        Assert.Equal("global", SkinChoice.Resolve("gone", "also-gone", "global", id => id == "global"));
        Assert.Equal(SkinChoice.Default, SkinChoice.Resolve("gone", null, "gone", _ => false));
    }
}
