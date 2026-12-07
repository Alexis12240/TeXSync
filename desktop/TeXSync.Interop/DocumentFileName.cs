namespace TeXSync.Interop;

public static class DocumentFileName
{
    public static string? SourceDirectory(string source) => Path.GetDirectoryName(source);

    public static string RelativeSourcePath(string? root, string path)
    {
        if (root is null)
        {
            return Path.GetFileName(path);
        }
        var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        return Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal)
            ? Path.GetFileName(path) : relative;
    }

    public static string CreateWorkspacePath(string parent, string title)
    {
        var folderName = Suggest(title);
        if (folderName.EndsWith(".tsync", StringComparison.OrdinalIgnoreCase))
        {
            folderName = folderName[..^6].TrimEnd(' ', '.');
        }
        return Path.Combine(parent, "TeXSync - " + folderName);
    }

    public static string DisplayName(string path) => Path.GetFileName(path);

    public static string TitleFromPath(string path) => Path.GetFileNameWithoutExtension(path);

    public static string Suggest(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = string.Concat(title.Select(c => invalid.Contains(c) ? ' ' : c));
        var name = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim(' ', '.');
        if (name.Length == 0)
        {
            return "Documento TeXSync";
        }
        var stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".Contains(stem[3]))
        {
            return $"TeXSync {name}";
        }
        return name;
    }
}
