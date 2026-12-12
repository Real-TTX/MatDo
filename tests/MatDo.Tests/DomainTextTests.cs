using MatDo.Localization;

namespace MatDo.Tests;

/// <summary>The texts of the domain package (MatDo.Domain.Texts.Text) are MatDo's: the same keys with the same English and German texts as the catalog.</summary>
public sealed class DomainTextTests
{
    [Fact]
    public void The_domain_texts_are_those_of_the_catalog()
    {
        var wrong = MatDo.Domain.Texts.Text.All
            .Where(t => TextCatalog.Find(t.Key, "en") != t.En || TextCatalog.Find(t.Key, "de") != t.De)
            .Select(t => $"{t.Key}: \"{t.En}\" / \"{t.De}\" – catalog \"{TextCatalog.Find(t.Key, "en")}\" / \"{TextCatalog.Find(t.Key, "de")}\"")
            .ToList();
        Assert.Empty(wrong);
    }

    [Fact]
    public void The_domain_speaks_the_language_of_the_request()
    {
        Assert.Equal("Jeden Tag", Languages.In("de", () => MatDo.Domain.Parsing.Recurrence.Describe("d:1")));
        Assert.Equal("Every day", Languages.In("en", () => MatDo.Domain.Parsing.Recurrence.Describe("d:1")));
    }
}
