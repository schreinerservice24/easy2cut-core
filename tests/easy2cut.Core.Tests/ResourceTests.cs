using System.Collections;
using System.Globalization;
using System.Resources;
using CoreMessages = easy2cut.Resources.Messages;
using NestingMessages = easy2cut.Nesting.Resources.Messages;

namespace easy2cut.Tests
{
    /// <summary>
    /// Every message exists in English (neutral) and German, with the same placeholders.
    /// </summary>
    public class ResourceTests
    {
        public static TheoryData<string> Assemblies => new() { "Core", "Nesting" };

        [Theory]
        [MemberData(nameof(Assemblies))]
        public void German_resources_are_complete(string assembly)
        {
            var rm = assembly == "Core" ? CoreMessages.ResourceManager : NestingMessages.ResourceManager;
            var neutral = Entries(rm, CultureInfo.InvariantCulture);
            var german = Entries(rm, CultureInfo.GetCultureInfo("de"));
            Assert.Equal(neutral.Keys.OrderBy(k => k), german.Keys.OrderBy(k => k));
            foreach (var key in neutral.Keys)
            {
                Assert.NotEqual(neutral[key], german[key]);
                Assert.Equal(Placeholders(neutral[key]), Placeholders(german[key]));
            }
        }

        [Fact]
        public void German_culture_returns_German_text()
        {
            Assert.Equal("Schnittfuge darf nicht negativ sein.", CoreMessages.ResourceManager.GetString(nameof(CoreMessages.KerfNegative), CultureInfo.GetCultureInfo("de-DE")));
        }

        private static Dictionary<string, string> Entries(ResourceManager rm, CultureInfo culture)
        {
            var set = rm.GetResourceSet(culture, true, false)!;
            return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        }

        private static string Placeholders(string text) =>
            string.Join(",", System.Text.RegularExpressions.Regex.Matches(text, @"\{(\d+)").Select(m => m.Groups[1].Value).OrderBy(x => x));
    }
}
