using Rarugitu.EfMicro.Metadata;

namespace Rarugitu.EfMicro.Tests.Fixes.Model;

/// <summary>M-8: the bool/string converter reads only its two values (case-insensitive) and rejects other text.</summary>
public class BoolToStringConverterTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("False", false)]
    public void Reads_its_two_values_case_insensitively(string stored, bool expected)
        => Assert.Equal(expected, new BoolToStringConverter("false", "true").ConvertFromProvider(stored));

    [Theory]
    [InlineData("1")]
    [InlineData("yes")]
    [InlineData("")]
    public void Rejects_other_text(string stored)
    {
        var error = Assert.Throws<FormatException>(() => new BoolToStringConverter("false", "true").ConvertFromProvider(stored));
        Assert.Contains("expected 'true' or 'false'", error.Message);
    }

    [Fact]
    public void Custom_values_work_the_same_way()
    {
        var converter = new BoolToStringConverter("N", "Y");

        Assert.Equal("Y", converter.ConvertToProvider(true));
        Assert.Equal(true, converter.ConvertFromProvider("y"));
        Assert.Equal(false, converter.ConvertFromProvider("n"));
        Assert.Throws<FormatException>(() => converter.ConvertFromProvider("1"));
    }
}
