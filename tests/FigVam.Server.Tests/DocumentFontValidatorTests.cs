using FigVam.Domain.Documents;

namespace FigVam.Server.Tests;

public sealed class DocumentFontValidatorTests
{
    [Theory]
    [InlineData("font/woff2")]
    [InlineData("font/woff")]
    [InlineData("font/ttf")]
    [InlineData("font/otf")]
    public void RecognizesSupportedFontTypes(string type) => Assert.True(DocumentFontValidator.IsFontContentType(type));

    [Fact]
    public void WeightRangesOverlapOnlyWithinSameStyle()
    {
        var variable = new DocumentFontFace(Guid.NewGuid(), Guid.NewGuid(), "Variable", 100, 900, DocumentFontStyle.Normal);
        var bold = new DocumentFontFace(Guid.NewGuid(), Guid.NewGuid(), "Bold", 700, 700, DocumentFontStyle.Normal);
        Assert.True(DocumentFontValidator.ValidFace(variable));
        Assert.True(DocumentFontValidator.ValidFace(bold));
        Assert.True(DocumentFontValidator.Overlaps(variable, bold));
        Assert.False(DocumentFontValidator.Overlaps(variable, bold with { Style = DocumentFontStyle.Italic }));
        Assert.False(DocumentFontValidator.Overlaps(variable, bold with { WeightFrom = 901, WeightTo = 1000 }));
        Assert.False(DocumentFontValidator.ValidFace(variable with { WeightFrom = 0 }));
        Assert.False(DocumentFontValidator.ValidFace(variable with { WeightTo = 99 }));
        Assert.False(DocumentFontValidator.ValidFace(variable with { WeightTo = 1001 }));
        Assert.False(DocumentFontValidator.ValidFace(variable with { Style = (DocumentFontStyle)99 }));
        Assert.False(DocumentFontValidator.ValidFace(variable with { Name = "bad\nname" }));
    }

    [Fact]
    public void MissingAssetsAndDuplicateIdentifiersAreRejected()
    {
        var face = new DocumentFontFace(Guid.NewGuid(), Guid.NewGuid(), "Regular", 400, 400, DocumentFontStyle.Normal);
        var family = new DocumentFontFamily(Guid.NewGuid(), "Test family", [face]);
        Assert.True(DocumentFontValidator.IsValid([], []));
        Assert.False(DocumentFontValidator.IsValid([family], []));
        Assert.False(DocumentFontValidator.IsValid([family with { Faces = [] }], []));
        Assert.False(DocumentFontValidator.IsValid([family with { Id = face.Id }], []));
        var png = new DocumentAsset(face.AssetId!.Value, "image/png", new string('a', 64), 100, 1, 1);
        Assert.False(DocumentFontValidator.IsValid([family], [png]));
        Assert.True(DocumentFontValidator.IsValid([], [png]));
    }
    [Theory]
    [InlineData("https://fonts.gstatic.com/s/oswald/v57/TK3_WkUHHAIjg75cFRf3bXL8LICs1_FvsUZiZQ.woff2", true)]
    [InlineData("http://fonts.gstatic.com/s/a/v1/b.woff2", false)]
    [InlineData("https://fonts.gstatic.com.evil.example/s/a/v1/b.woff2", false)]
    [InlineData("https://fonts.gstatic.com@127.0.0.1/s/a/v1/b.woff2", false)]
    [InlineData("https://fonts.gstatic.com:443/s/a/v1/b.woff2", false)]
    [InlineData("https://fonts.gstatic.com/s/a/v1/b.woff2?secret=x", false)]
    [InlineData("https://fonts.gstatic.com/s/a/v1/../b.woff2", false)]
    [InlineData("https://fonts.gstatic.com/s/a/v1/b.woff2#x", false)]
    [InlineData("https://fonts.gstatic.com/s/a/v1/b.woff2\\n", false)]
    [InlineData("https://fonts.googleapis.com/css2?family=Oswald", false)]
    public void ExternalSourcesAreStrictlyAllowlisted(string url, bool accepted) =>
        Assert.Equal(accepted, ExternalFontSource.IsAllowed(url));

    [Fact]
    public void ExternalFacesRequireNoAssetAndShareExistingWeightAndFaceLimits()
    {
        const string url = "https://fonts.gstatic.com/s/oswald/v57/TK3_WkUHHAIjg75cFRf3bXL8LICs1_FvsUZiZQ.woff2";
        var face = new DocumentFontFace(Guid.NewGuid(), null, "Regular", 400, 400, DocumentFontStyle.Normal, url);
        var family = new DocumentFontFamily(Guid.NewGuid(), "Oswald", [face]);
        Assert.True(DocumentFontValidator.IsValid([family], []));
        Assert.False(DocumentFontValidator.IsValid([family with { Faces = [face with { AssetId = Guid.NewGuid() }] }], []));
        Assert.False(DocumentFontValidator.IsValid([family with { Faces = [face with { ExternalUrl = null }] }], []));
        Assert.False(DocumentFontValidator.IsValid([family with { Faces = [face, face with { Id = Guid.NewGuid() }] }], []));
        var tooMany = Enumerable.Range(1, DocumentFontValidator.MaxExternalFaces + 1).Select(i =>
            new DocumentFontFamily(Guid.NewGuid(), "Family " + i, [face with { Id = Guid.NewGuid() }])).ToArray();
        Assert.False(DocumentFontValidator.IsValid(tooMany, []));
    }
}
