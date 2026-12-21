using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace Crew.App.Services;

/// <summary>
/// Spelling fixes from Windows' own spell checker (the one Word, Edge and the Windows text boxes use, with the words
/// people added to its dictionary), in the language Windows shows, else English. Used by Alt+Enter on a word.
/// Runs on a thread of its own: the checker is made once and used from there only.
/// </summary>
public static class Spelling
{
    /// <summary>Fixes offered at most.</summary>
    public const int MaxSuggestions = 6;

    private static readonly Lazy<Task<ISpellChecker?>> Checker = new(() => Task.Run(Create));
    private static readonly SemaphoreSlim One = new(1, 1);

    /// <summary>
    /// The fixes for <paramref name="word"/>, best first: empty when Windows can't suggest any, null when it's spelled
    /// right (or no checker is installed).
    /// </summary>
    public static async Task<IReadOnlyList<string>?> SuggestAsync(string word)
    {
        if (await Checker.Value is not { } checker) return null;
        await One.WaitAsync();
        try
        {
            return await Task.Run(() =>
            {
                if (Correct(checker, word)) return null;
                checker.Suggest(word, out var list);
                var found = new List<string>();
                var one = new string[1];
                while (found.Count < MaxSuggestions && list.Next(1, one, IntPtr.Zero) == 0)
                    if (!string.IsNullOrWhiteSpace(one[0]) && one[0] != word) found.Add(one[0]);
                Marshal.ReleaseComObject(list);
                return (IReadOnlyList<string>?)found;
            });
        }
        catch (Exception ex) { Log.Write($"spelling: {word}: {ex.Message}"); return null; }
        finally { One.Release(); }
    }

    /// <summary>Adds the word to Windows' dictionary (every app that checks spelling takes it as right from now on).</summary>
    public static async Task AddAsync(string word)
    {
        if (await Checker.Value is not { } checker) return;
        await One.WaitAsync();
        try { await Task.Run(() => checker.Add(word)); }
        catch (Exception ex) { Log.Write($"spelling: add {word}: {ex.Message}"); }
        finally { One.Release(); }
    }

    private static bool Correct(ISpellChecker checker, string word)
    {
        checker.Check(word, out var errors);
        try { return errors.Next(out var error) != 0 || error is null; }
        finally { Marshal.ReleaseComObject(errors); }
    }

    private static ISpellChecker? Create()
    {
        try
        {
            var factory = (ISpellCheckerFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC"))!)!;
            foreach (var tag in new[] { CultureInfo.CurrentUICulture.Name, CultureInfo.CurrentCulture.Name, "en-US" }.Where(t => t.Length > 0).Distinct())
            {
                if (factory.IsSupported(tag) == 0) continue;
                Log.Write($"spelling: Windows' checker in {tag}");
                return factory.CreateSpellChecker(tag);
            }
            Log.Write("spelling: no Windows spell checker for this language");
        }
        catch (Exception ex) { Log.Write("spelling: Windows' checker unavailable: " + ex.Message); }
        return null;
    }

    // Windows' spelling API (spellcheck.h). Only the members used are called; the rest keep the vtable's order.

    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        IEnumString SupportedLanguages { get; }
        int IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
    }

    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetLanguageTag();
        void Check([MarshalAs(UnmanagedType.LPWStr)] string text, out IEnumSpellingError errors);
        void Suggest([MarshalAs(UnmanagedType.LPWStr)] string word, out IEnumString suggestions);
        void Add([MarshalAs(UnmanagedType.LPWStr)] string word);
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig] int Next(out ISpellingError? error); // S_OK 0, S_FALSE 1 at the end
    }

    [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        uint StartIndex { get; }
        uint Length { get; }
    }
}
