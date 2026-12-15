using System.Runtime.CompilerServices;

namespace MatDo.UiTests;

/// <summary>The windows of the tests speak German, on a German computer and on the English runners of CI alike (MatDesign docs/LANGUAGES.md, section 6); LanguageTests switches on its own.</summary>
internal static class GermanTexts
{
    [ModuleInitializer]
    internal static void Pin() => App.ApplyLanguage("de");
}
