using System.IO;
using Kiritori.Services.Ocr;
using Xunit;

public class GlmOcrResponseTests
{
    [Fact] public void PreservesLiteralSpacingAndLineEndings()
    {
        var result = GlmOcrResponse.Parse("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"\\n    C:\\\\Users\\\\demo\\n\\nhttps://example.org/a?b=12&c=3\\n  \"}}]}");
        Assert.Equal("\n    C:\\Users\\demo\n\nhttps://example.org/a?b=12&c=3\n  ", result.UnformattedText);
        Assert.Equal("\r\n    C:\\Users\\demo\r\n\r\nhttps://example.org/a?b=12&c=3\r\n  ", result.Text);
        Assert.Null(result.Words);
    }
    [Theory]
    [InlineData("length")]
    [InlineData("error")]
    [InlineData("tool_calls")]
    public void RejectsIncompleteResult(string finish)
        => Assert.Throws<InvalidDataException>(() => GlmOcrResponse.Parse("{\"choices\":[{\"finish_reason\":\"" + finish + "\",\"message\":{\"content\":\"partial\"}}]}"));
    [Fact] public void EmptyResultIsNotAnError()
        => Assert.Equal("", GlmOcrResponse.Parse("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"\"}}]}").Text);
    [Fact] public void RejectsControlCharacters()
        => Assert.Throws<InvalidDataException>(() => GlmOcrResponse.Parse("{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"content\":\"x\\u0000y\"}}]}"));
}
