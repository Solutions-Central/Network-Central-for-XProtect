using NetworkCentral.Core.Text;

namespace NetworkCentral.Tests;

public class JsonTests
{
    [Fact]
    public void Parses_nested_values_and_reads_through_missing_properties()
    {
        Json j = Json.Parse("{\"a\":{\"b\":[1,2.5,\"x\",true,null]},\"s\":\"4.32\"}");
        Assert.Equal(1, j["a"]["b"][0].Int);
        Assert.Equal(2.5, j["a"]["b"][1].Number);
        Assert.Equal("x", j["a"]["b"][2].Text);
        Assert.True(j["a"]["b"][3].Bool);
        Assert.Equal(JsonKind.Null, j["a"]["b"][4].Kind);
        Assert.Equal(JsonKind.Missing, j["nope"]["deeper"][3].Kind);
        Assert.Null(j["s"].Number);
        Assert.Equal(4.32, j["s"].NumberLoose);
    }

    [Fact]
    public void Round_trips_escapes_and_unicode()
    {
        string original = "quote \" back \\ tab \t line \n ctrl " + (char)1 + " sep " + (char)0x2028 + " é ✓";
        Json j = Json.Obj().Set("t", original);
        string text = j.ToString();
        Assert.DoesNotContain((char)0x2028, text);
        Assert.Equal(original, Json.Parse(text)["t"].Text);
        Assert.Equal(char.ConvertFromUtf32(0x1F600), Json.Parse("\"\\ud83d\\ude00\"").Text);
    }

    [Fact]
    public void Writes_numbers_invariantly_and_skips_missing_values()
    {
        var j = Json.Obj().Set("d", 1.5).Set("l", 12L).Set("n", (long?)null).Set("m", Json.Missing);
        Assert.Equal("{\"d\":1.5,\"l\":12,\"n\":null}", j.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{\"a\" 1}")]
    [InlineData("[1,]")]
    [InlineData("\"unterminated")]
    [InlineData("tru")]
    [InlineData("{} extra")]
    public void Rejects_malformed_text(string text)
    {
        Assert.Throws<FormatException>(() => Json.Parse(text));
    }

    [Fact]
    public void Refuses_absurd_nesting()
    {
        string deep = new string('[', 500) + new string(']', 500);
        Assert.Throws<FormatException>(() => Json.Parse(deep));
    }

    [Fact]
    public void Set_replaces_an_existing_property()
    {
        var j = Json.Obj().Set("a", 1L).Set("b", 2L).Set("a", 3L);
        Assert.Equal("{\"a\":3,\"b\":2}", j.ToString());
    }
}
