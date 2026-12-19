using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;

namespace Kumoa.Services;

/// <summary>
/// Loads the active language dictionary into Application.Resources so XAML can use
/// {DynamicResource Key} and switch languages live without restarting.
/// </summary>
public sealed class LocalizationService
{
    public const string Chinese = "zh-CN";
    public const string English = "en-US";

    private readonly Application _application;
    private ResourceInclude? _current;

    public LocalizationService(Application application)
    {
        _application = application;
    }

    public string CurrentLanguage { get; private set; } = Chinese;
    public bool IsChinese => CurrentLanguage == Chinese;

    public event EventHandler? LanguageChanged;

    public void Initialize(string language) => Apply(Normalize(language), raiseEvent: false);

    public void SetLanguage(string language)
    {
        var normalized = Normalize(language);
        if (normalized == CurrentLanguage && _current is not null)
            return;
        Apply(normalized, raiseEvent: true);
    }

    public string Get(string key)
    {
        if (_current?.Loaded is { } dictionary &&
            dictionary.TryGetResource(key, null, out var value) &&
            value is string text)
            return text;
        return key;
    }

    public string Format(string key, params object[] args) => string.Format(Get(key), args);

    private void Apply(string language, bool raiseEvent)
    {
        var include = new ResourceInclude(new Uri("avares://Kumoa/"))
        {
            Source = new Uri($"avares://Kumoa/Resources/Strings.{language}.axaml"),
        };

        if (_current is not null)
            _application.Resources.MergedDictionaries.Remove(_current);
        _application.Resources.MergedDictionaries.Add(include);
        _current = include;
        CurrentLanguage = language;
        if (raiseEvent)
            LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string Normalize(string? language)
        => language is not null && language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? English : Chinese;
}
