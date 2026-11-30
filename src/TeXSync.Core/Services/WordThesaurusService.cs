// SPDX-License-Identifier: Apache-2.0
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TeXSync.Core.Services;

public sealed class WordThesaurusService
{
    private const string Source = "https://raw.githubusercontent.com/LibreOffice/dictionaries/79195b017e6d70151337856c59e7d13d311d6630/";
    private const int MaxDictionaryBytes = 32 * 1024 * 1024;
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = MaxDictionaryBytes };
    private static readonly string Cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TeXSync", "Thesaurus");

    public sealed class DictionarySource
    {
        internal DictionarySource(string name, string path, string sha256, Uri credits) =>
            (Name, Path, Sha256, Credits) = (name, path, sha256, credits);

        public string Name { get; }
        public Uri Credits { get; }
        internal string Path { get; }
        internal string Sha256 { get; }
        internal string CachePath => System.IO.Path.Combine(Cache, $"{Sha256}.dat");
    }

    public static DictionarySource? ForLanguage(string language) => language.Split('-')[0].ToLowerInvariant() switch
    {
        "es" => new("español", "es/th_es_v2.dat", "EE0B7AD7DFEDE636AA5D5509CBBCBAB59BEF4CB8CBDFF01F9528B15BD139B889",
            new Uri(Source + "es/README_th_es.txt")),
        "en" => new("inglés", "en/th_en_US_v2.dat", "8A3E4637450B7277428DA248F0A604B5C92942BC30507220C051181462340F39",
            new Uri(Source + "en/WordNet_license.txt")),
        _ => null,
    };

    public async Task<IReadOnlyList<string>?> FindAsync(DictionarySource dictionary, string term)
    {
        var file = new FileInfo(dictionary.CachePath);
        if (!file.Exists || file.Length > MaxDictionaryBytes) return null;
        var data = await File.ReadAllBytesAsync(dictionary.CachePath).ConfigureAwait(false);
        return Verify(data, dictionary) ? await Task.Run(() => Find(data, term)).ConfigureAwait(false) : null;
    }

    public async Task DownloadAsync(DictionarySource dictionary)
    {
        var data = await Client.GetByteArrayAsync(new Uri(Source + dictionary.Path)).ConfigureAwait(false);
        if (!Verify(data, dictionary)) throw new InvalidDataException("La descarga del diccionario no coincide con la versión esperada.");
        Directory.CreateDirectory(Cache);
        var pending = Path.Combine(Cache, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(pending, data).ConfigureAwait(false);
            File.Move(pending, dictionary.CachePath, overwrite: true);
        }
        finally
        {
            File.Delete(pending);
        }
    }

    public static bool IsLoadError(Exception error) =>
        error is HttpRequestException or TaskCanceledException or UnauthorizedAccessException or IOException;

    private static bool Verify(byte[] data, DictionarySource source) =>
        data.Length <= MaxDictionaryBytes && Convert.ToHexString(SHA256.HashData(data)) == source.Sha256;

    public static IReadOnlyList<string> Find(byte[] data, string term)
    {
        using var input = new MemoryStream(data, writable: false);
        using var header = new StreamReader(input, Encoding.ASCII, leaveOpen: true);
        var encoding = header.ReadLine() switch
        {
            "ISO8859-1" => Encoding.Latin1,
            "UTF-8" => Encoding.UTF8,
            _ => throw new InvalidDataException("La codificación del diccionario no es compatible."),
        };
        input.Position = 0;
        using var reader = new StreamReader(input, encoding);
        reader.ReadLine();
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        term = term.Trim().Normalize();
        while (reader.ReadLine() is { } entry)
        {
            var split = entry.LastIndexOf('|');
            if (split <= 0 || !int.TryParse(entry.AsSpan(split + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                continue;
            var match = string.Equals(entry[..split].Normalize(), term, StringComparison.OrdinalIgnoreCase);
            for (var row = 0; row < count && reader.ReadLine() is { } sense; row++)
            {
                if (!match) continue;
                foreach (var value in sense.Split('|').Skip(1))
                {
                    var option = value.Trim();
                    const string similar = " (similar term)";
                    if (option.EndsWith(similar, StringComparison.Ordinal))
                        option = option[..^similar.Length];
                    else if (option.EndsWith(" term)", StringComparison.Ordinal) || option.EndsWith(" (antonym)", StringComparison.Ordinal))
                        continue;
                    if (option.Length != 0 && !option.Equals(term, StringComparison.OrdinalIgnoreCase) && seen.Add(option))
                        results.Add(option);
                    if (results.Count == 40) return results;
                }
            }
            if (match) return results;
        }
        return results;
    }

    public static (int Start, int Length) FindTerm(string text, int caret, int selected)
    {
        if (selected != 0)
        {
            while (selected > 0 && char.IsWhiteSpace(text[caret])) { caret++; selected--; }
            while (selected > 0 && char.IsWhiteSpace(text[caret + selected - 1])) selected--;
            return (caret, selected);
        }

        var left = caret;
        var right = caret;
        while (left > 0 && WordCharacter(text[left - 1])) left--;
        while (right < text.Length && WordCharacter(text[right])) right++;
        while (left < right && text[left] is '-' or '\'' or '’') left++;
        while (right > left && text[right - 1] is '-' or '\'' or '’') right--;
        return (left, right - left);

        static bool WordCharacter(char character) => char.IsLetter(character) ||
            char.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark || character is '-' or '\'' or '’';
    }
}
