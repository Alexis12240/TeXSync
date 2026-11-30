// SPDX-License-Identifier: Apache-2.0
using System.Runtime.InteropServices;

namespace TeXSync.Core.Services;

public readonly record struct WordSpellingIssue(int Start, int Length, IReadOnlyList<string> Suggestions);

public sealed partial class WindowsSpellCheckerService
{
    private static readonly Guid FactoryClass = new("7AB36653-1796-484B-BDFA-E74F1DB7C1DC");
    private static readonly Guid FactoryInterface = new("8E018A9D-2415-4677-BF08-794EA61F94BB");

    public Task<IReadOnlyList<WordSpellingIssue>> CheckAsync(string text, string language) =>
        Task.Run(() => Check(text, language));

    private static unsafe IReadOnlyList<WordSpellingIssue> Check(string text, string language)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var initialized = CoInitializeEx(0, 0);
        RequireSuccess(initialized);
        nint factory = 0, checker = 0, errors = 0;
        try
        {
            RequireSuccess(CoCreateInstance(in FactoryClass, 0, 1, in FactoryInterface, out factory));
            fixed (char* tag = language, value = text)
            {
                var create = (delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)Slot(factory, 5);
                RequireSuccess(create(factory, tag, &checker));
                var check = (delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)Slot(checker, 4);
                RequireSuccess(check(checker, value, &errors));
            }
            var next = (delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(errors, 3);
            var issues = new List<WordSpellingIssue>();
            while (issues.Count < 250)
            {
                nint failure = 0;
                var status = next(errors, &failure);
                RequireSuccess(status);
                if (status != 0 || failure == 0) break;
                try
                {
                    var first = (delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(failure, 3);
                    var length = (delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(failure, 4);
                    uint at, size;
                    RequireSuccess(first(failure, &at));
                    RequireSuccess(length(failure, &size));
                    if (at <= text.Length && size <= text.Length - at)
                    {
                        issues.Add(new((int)at, (int)size, Suggestions(checker, text.Substring((int)at, (int)size))));
                    }
                }
                finally { Release(failure); }
            }
            return issues;
        }
        finally
        {
            Release(errors);
            Release(checker);
            Release(factory);
            CoUninitialize();
        }
    }

    private static unsafe IReadOnlyList<string> Suggestions(nint checker, string word)
    {
        nint values = 0;
        var result = new List<string>();
        fixed (char* text = word)
        {
            var suggest = (delegate* unmanaged[Stdcall]<nint, char*, nint*, int>)Slot(checker, 5);
            if (suggest(checker, text, &values) < 0 || values == 0) return result;
        }
        try
        {
            var next = (delegate* unmanaged[Stdcall]<nint, uint, nint*, uint*, int>)Slot(values, 3);
            while (result.Count < 6)
            {
                nint value = 0;
                uint count = 0;
                if (next(values, 1, &value, &count) != 0 || count == 0) break;
                try
                {
                    if (Marshal.PtrToStringUni(value) is { } candidate) result.Add(candidate);
                }
                finally { Marshal.FreeCoTaskMem(value); }
            }
        }
        finally { Release(values); }
        return result;
    }

    private static unsafe nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    private static unsafe void Release(nint instance)
    {
        if (instance != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(instance, 2))(instance);
    }

    private static void RequireSuccess(int status)
    {
        if (status < 0) Marshal.ThrowExceptionForHR(status);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint apartment);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);
}
