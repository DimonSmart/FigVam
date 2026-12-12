using FigVam.Server.Mcp;

namespace FigVam.Server.Tests;

public sealed class McpResponseBudgetTests
{
    [Fact]
    public void OversizeResultOffersAnExplicitRetryWithoutPartialPayload()
    {
        var result = McpReadTools.Result("OK", new { payload = new string('x', 300_000) },
            requestedLimit: 100, availableFilters: ["offset", "limit", "includeRenderNodes"],
            suggestedArguments: new { limit = 50, includeRenderNodes = false });
        Assert.True(result.IsError);
        var data = result.StructuredContent!.Value;
        Assert.Equal("RESULT_TOO_LARGE", data.GetProperty("code").GetString());
        Assert.Equal(100, data.GetProperty("requestedLimit").GetInt32());
        Assert.Equal(50, data.GetProperty("suggestedLimit").GetInt32());
        Assert.False(data.GetProperty("suggestedArguments").GetProperty("includeRenderNodes").GetBoolean());
        Assert.False(data.TryGetProperty("payload", out _));
        Assert.NotEqual(true, McpReadTools.Result("OK", new { payload = "small" }).IsError);
    }
}
