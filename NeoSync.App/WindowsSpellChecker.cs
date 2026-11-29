using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace NeoSync.App;

internal enum SpellingAction { Suggest = 1, Replace = 2, Delete = 3 }

/// <summary>A misspelling in UTF-16 offsets. Replace carries the checker's single replacement;
/// Delete marks a repeated word.</summary>
internal readonly record struct SpellingIssue(int Start, int Length, SpellingAction Action, string? Replacement)
{
    public int End => Start + Length;
}

/// <summary>
/// The Windows spell checker (ISpellChecker), called directly. WPF's built-in checking calls the
/// same engine one word at a time and fetches suggestions for every misspelling up front, which
/// makes it far slower; here whole ranges are checked at once and suggestions are fetched only
/// for the word the menu opens on. Instances belong to the thread that created them.
/// </summary>
internal sealed class WindowsSpellChecker
{
    private static readonly Guid FactoryClassId = new("7AB36653-1796-484B-BDFA-E74F1DB7C1DC");

    [ThreadStatic] private static ISpellCheckerFactory? _factory;
    [ThreadStatic] private static bool _unavailable;
    [ThreadStatic] private static Dictionary<string, WindowsSpellChecker?>? _checkers;

    private readonly ISpellChecker _checker;

    private WindowsSpellChecker(ISpellChecker checker) => _checker = checker;

    /// <summary>The checker for an IETF language tag, or null if Windows can't check that language.</summary>
    public static WindowsSpellChecker? ForLanguage(string languageTag)
    {
        _checkers ??= new(StringComparer.OrdinalIgnoreCase);
        if (_checkers.TryGetValue(languageTag, out var cached)) return cached;
        WindowsSpellChecker? checker = null;
        try
        {
            ISpellCheckerFactory? factory = Factory();
            if (factory is not null && factory.IsSupported(languageTag))
                checker = new WindowsSpellChecker(factory.CreateSpellChecker(languageTag));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            checker = null;
        }
        _checkers[languageTag] = checker;
        return checker;
    }

    private static ISpellCheckerFactory? Factory()
    {
        if (_factory is not null || _unavailable) return _factory;
        try
        {
            Type? type = Type.GetTypeFromCLSID(FactoryClassId, throwOnError: false);
            _factory = type is null ? null : Activator.CreateInstance(type) as ISpellCheckerFactory;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or System.Reflection.TargetInvocationException)
        {
            _factory = null;
        }
        _unavailable = _factory is null;
        return _factory;
    }

    /// <summary>Appends the misspellings in text[start..end) to <paramref name="issues"/>, in order.</summary>
    public void Check(string text, int start, int end, List<SpellingIssue> issues)
    {
        if (end <= start) return;
        string range = start == 0 && end == text.Length ? text : text.Substring(start, end - start);
        IEnumSpellingError? errors = null;
        try
        {
            errors = _checker.Check(range);
            while (errors.Next(out ISpellingError? error) == 0 && error is not null)
            {
                try
                {
                    var action = (SpellingAction)error.get_CorrectiveAction();
                    if (action is SpellingAction.Suggest or SpellingAction.Replace or SpellingAction.Delete)
                    {
                        string? replacement = action == SpellingAction.Replace ? error.get_Replacement() : null;
                        issues.Add(new SpellingIssue(start + (int)error.get_StartIndex(), (int)error.get_Length(),
                            action, replacement));
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(error);
                }
            }
        }
        catch (COMException)
        {
            // A failed check leaves the range unmarked rather than interrupting editing.
        }
        finally
        {
            if (errors is not null) Marshal.ReleaseComObject(errors);
        }
    }

    /// <summary>Suggested corrections for a word, best first; empty if there are none.</summary>
    public List<string> Suggest(string word, int max)
    {
        var suggestions = new List<string>();
        IEnumString? items = null;
        try
        {
            items = _checker.Suggest(word);
            var item = new string[1];
            while (suggestions.Count < max && items.Next(1, item, IntPtr.Zero) == 0)
                suggestions.Add(item[0]);
        }
        catch (COMException)
        {
        }
        finally
        {
            if (items is not null) Marshal.ReleaseComObject(items);
        }
        return suggestions;
    }

    // Declarations follow spellcheck.h; only the leading vtable entries that are called are declared.
    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        IEnumString get_SupportedLanguages();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
    }

    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string get_LanguageTag();
        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
        IEnumString Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig]
        int Next(out ISpellingError? value);
    }

    [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        uint get_StartIndex();
        uint get_Length();
        int get_CorrectiveAction();
        [return: MarshalAs(UnmanagedType.LPWStr)]
        string? get_Replacement();
    }
}
