using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Kumoa.Core.Tests;

public class LocalizationTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly Regex DynamicResourceRegex = new(@"\{DynamicResource\s+([A-Za-z0-9_]+)\}", RegexOptions.Compiled);
    private static readonly Regex StaticResourceRegex = new(@"\{StaticResource\s+([A-Za-z0-9_]+)\}", RegexOptions.Compiled);
    private static readonly Regex CodeStringKeyRegex = new(@"(?:Get|Format)\(""([A-Za-z0-9_]+)""", RegexOptions.Compiled);

    private static string UiDirectory => Path.Combine(RepoPaths.Root, "src", "Kumoa");

    private static Dictionary<string, string> LoadStrings(string language)
    {
        var path = Path.Combine(UiDirectory, "Resources", $"Strings.{language}.axaml");
        var document = XDocument.Load(path);
        return document.Root!.Elements()
            .Where(e => e.Name.LocalName == "String")
            .ToDictionary(e => (string)e.Attribute(Xaml + "Key")!, e => e.Value);
    }

    private static HashSet<string> LoadAllResourceKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in new[]
                 {
                     Path.Combine("Resources", "Strings.zh-CN.axaml"),
                     Path.Combine("Resources", "Strings.en-US.axaml"),
                     Path.Combine("Styles", "Theme.axaml"),
                     Path.Combine("Styles", "Icons.axaml"),
                 })
        {
            var document = XDocument.Load(Path.Combine(UiDirectory, file));
            foreach (var element in document.Descendants())
            {
                var key = (string?)element.Attribute(Xaml + "Key");
                if (!string.IsNullOrEmpty(key))
                    keys.Add(key);
            }
        }

        return keys;
    }

    private static IEnumerable<string> UiSourceFiles(string pattern)
    {
        return Directory.EnumerateFiles(UiDirectory, pattern, SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                           !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    [Fact]
    public void ChineseAndEnglishDictionaries_HaveIdenticalNonEmptyKeys()
    {
        var zh = LoadStrings("zh-CN");
        var en = LoadStrings("en-US");

        Assert.Equal(zh.Keys.OrderBy(k => k), en.Keys.OrderBy(k => k));
        Assert.All(zh, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), $"Empty zh-CN value for {pair.Key}"));
        Assert.All(en, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value), $"Empty en-US value for {pair.Key}"));
    }

    [Fact]
    public void AllDynamicAndStaticResourceReferences_ResolveToDefinedResources()
    {
        var resources = LoadAllResourceKeys();
        var missing = new List<string>();

        foreach (var file in UiSourceFiles("*.axaml"))
        {
            var text = File.ReadAllText(file);
            foreach (Match match in DynamicResourceRegex.Matches(text))
            {
                var key = match.Groups[1].Value;
                if (!resources.Contains(key))
                    missing.Add($"{Path.GetFileName(file)}: DynamicResource {key}");
            }

            foreach (Match match in StaticResourceRegex.Matches(text))
            {
                var key = match.Groups[1].Value;
                if (!resources.Contains(key))
                    missing.Add($"{Path.GetFileName(file)}: StaticResource {key}");
            }
        }

        Assert.True(missing.Count == 0, "Unresolved resource references:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void CSharpLocalizationKeys_ExistInBothLanguages()
    {
        var zh = LoadStrings("zh-CN");
        var en = LoadStrings("en-US");
        var missing = new List<string>();

        foreach (var file in UiSourceFiles("*.cs"))
        {
            var text = File.ReadAllText(file);
            foreach (Match match in CodeStringKeyRegex.Matches(text))
            {
                var key = match.Groups[1].Value;
                if (!zh.ContainsKey(key) || !en.ContainsKey(key))
                    missing.Add($"{Path.GetFileName(file)}: {key}");
            }
        }

        Assert.True(missing.Count == 0, "Localization keys missing from a dictionary:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void ProxyAndNetworkSettingsStrings_Exist()
    {
        var zh = LoadStrings("zh-CN");
        var en = LoadStrings("en-US");
        foreach (var key in new[]
                 {
                     "SettingsNavNetwork", "ProxyTitle", "ProxySubtitle", "ProxyUrlLabel", "ProxyUrlPlaceholder",
                     "ProxyUrlHint", "ProxyBypassLocal", "ProxyBypassLocalDesc", "ProxySave", "ProxyClear",
                     "ProxySaved", "ProxyCleared", "ProxyDisabledStatus", "ProxyEnabledStatusFormat",
                     "ProxyUrlInvalid", "ProxyScopeHint", "ProxyEnableLabel", "ProxyEnableDesc",
                     "ProxyPriorityLabel", "ProxyPriorityHint", "ProxyPriorityAlways", "ProxyPriorityAlwaysDesc",
                     "ProxyPriorityPreferProxy", "ProxyPriorityPreferProxyDesc", "ProxyPriorityPreferDirect",
                     "ProxyPriorityPreferDirectDesc", "ProxyUrlRequiredWhenEnabled", "ProxyEnabledNoUrlStatus",
                     "LinkCleanupScopeLabel", "LinkCleanupScopeHint", "LinkCleanupScopeFolderNameFormat",
                     "LinkCleanupScopeUnfiled", "LinkCleanupScopeOptionFormat", "LinkCleanupNoneInScope",
                 })
        {
            Assert.True(zh.ContainsKey(key), $"Missing zh-CN key {key}");
            Assert.True(en.ContainsKey(key), $"Missing en-US key {key}");
        }
    }
}
