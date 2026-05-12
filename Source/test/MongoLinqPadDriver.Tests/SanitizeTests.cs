namespace MongoLinqPadDriver.Tests;

public class SanitizeTests
{
    [Test]
    [Arguments("users",       "users")]
    [Arguments("_id",         "_id")]
    [Arguments("first_name",  "first_name")]
    [Arguments("first-name",  "first_name")]
    [Arguments("user.name",   "user_name")]
    [Arguments("field name",  "field_name")]
    [Arguments("a!@#b",       "a___b")]
    [Arguments("abc123",      "abc123")]
    public async Task Sanitize_SpecialChars_ReplacedWithUnderscores(string input, string expected)
    {
        var result = ProxyTypeGenerator.Sanitize(input);
        await Assert.That(result).IsEqualTo(expected);
    }

    [Test]
    [Arguments("123field",  "_123field")]
    [Arguments("99",        "_99")]
    [Arguments("1abc",      "_1abc")]
    public async Task Sanitize_LeadingDigit_PrefixedWithUnderscore(string input, string expected)
    {
        var result = ProxyTypeGenerator.Sanitize(input);
        await Assert.That(result).IsEqualTo(expected);
    }

    [Test]
    public async Task Sanitize_EmptyString_ReturnsUnnamed()
    {
        var result = ProxyTypeGenerator.Sanitize("");
        await Assert.That(result).IsEqualTo("_unnamed");
    }

    [Test]
    public async Task Sanitize_DoesNotEscapeCSharpKeywords()
    {
        // Keyword escaping (@ prefix) is caller responsibility, not Sanitize's job
        var result = ProxyTypeGenerator.Sanitize("class");
        await Assert.That(result).IsEqualTo("class");
    }

    [Test]
    public async Task Sanitize_UnderscorePrefix_PreservesUnderscores()
    {
        // Underscores are valid identifier chars and must pass through untouched
        var result = ProxyTypeGenerator.Sanitize("__v");
        await Assert.That(result).IsEqualTo("__v");
    }

    [Test]
    public async Task Sanitize_ResultIsAlwaysValidCSharpIdentifierStart()
    {
        // Any result must not start with a digit
        var inputs = new[] { "0start", "9nine", "123", "5_field" };
        foreach (var input in inputs)
        {
            var result = ProxyTypeGenerator.Sanitize(input);
            await Assert.That(char.IsDigit(result[0])).IsFalse();
        }
    }
}
