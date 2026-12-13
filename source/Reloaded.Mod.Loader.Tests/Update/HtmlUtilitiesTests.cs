using Reloaded.Mod.Loader.Update.Utilities;

namespace Reloaded.Mod.Loader.Tests.Update;

public class HtmlUtilitiesTests
{
    [Fact]
    public void ConvertToPlainText_KeepsSpaceBetweenInlineElements()
    {
        Assert.Equal("one two", HtmlUtilities.ConvertToPlainText("<b>one</b> <i>two</i>"));
    }

    [Fact]
    public void ConvertToPlainText_DoesNotAddLeadingOrTrailingSpace()
    {
        Assert.Equal("one", HtmlUtilities.ConvertToPlainText(" <b>one</b> "));
    }
}
