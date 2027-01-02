using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Un trozo de una versión: su nombre dentro de ella y la huella con la que se guarda, una sola vez aunque lo usen muchas.</summary>
internal sealed record VersionPart(string Name, string Hash);

/// <summary>Cómo estaba el documento en un momento.</summary>
/// <param name="Since">Cuándo se empezó: los guardados seguidos de un rato son la misma versión.</param>
/// <param name="Marked">Guardada con nombre: no se quita nunca.</param>
/// <param name="File">El archivo principal entre sus partes.</param>
internal sealed record SavedVersion(string Id, DateTimeOffset Since, DateTimeOffset Date, string Author, string Name, bool Marked, string File, ImmutableArray<VersionPart> Parts)
{
    /// <summary>El nombre de la que se hace sola al guardar.</summary>
    public const string Own = "Tus cambios";

    /// <summary>El nombre de la que conserva el archivo como lo dejó otro programa.</summary>
    public const string Opened = "Como estaba al abrir";
}

/// <summary>
/// Un comentario que no cabe en el formato del documento: el código de LaTeX no tiene comentarios de revisión, y los de
/// PowerPoint aún no se escriben. Va unido a su sitio por el texto que comenta.
/// </summary>
/// <param name="Slide">La diapositiva comentada, desde 0; -1 si no es una presentación.</param>
internal sealed record SideComment(string Id, string Author, string Date, string Quote, string Text, string? ParentId = null, bool Done = false, int Slide = -1);

/// <summary>Lo que un proyecto sabe además del documento. Es <c>proyecto.json</c> dentro del archivo.</summary>
/// <param name="Document">El nombre del documento en su carpeta; <c>null</c> en el historial de un archivo que no es un proyecto.</param>
internal sealed record ProjectIndex(int Format, string? Document, ImmutableArray<SavedVersion> Versions, ImmutableArray<SideComment> Comments)
{
    public static ProjectIndex Empty { get; } = new(ProjectFile.CurrentFormat, null, [], []);
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ProjectIndex))]
internal sealed partial class ProjectJson : JsonSerializerContext;

/// <summary>
/// El archivo que hay detrás de una ventana y sus versiones (ADR-0036). Un proyecto <c>.tsync</c> es un ZIP con el documento
/// en su formato de siempre, sus imágenes y referencias, y sus versiones. En los demás archivos, que no tienen dónde
/// llevarlas, las versiones se guardan en este equipo; la primera es siempre el original, antes de escribir encima.
/// </summary>
internal sealed class ProjectFile : IDisposable
{
    public const string Extension = ".tsync";
    public const int CurrentFormat = 1;

    private const string IndexEntry = "proyecto.json";
    private const string DocumentFolder = "documento/";
    private const string PartFolder = "partes/";
    private const string PackageMark = "!/";

    /// <summary>Lo guardado seguido durante este rato es una sola versión.</summary>
    private static readonly TimeSpan SameVersion = TimeSpan.FromMinutes(10);

    /// <summary>Con más, se quitan las más viejas sin nombre, menos la primera.</summary>
    private const int MostVersions = 100;

    private static readonly string[] Packages = [".docx", ".docm", ".pptx", ".pptm"];

    private readonly Lock _gate = new();
    private readonly string? _folder;
    private readonly FileStream? _inUse;

    /// <summary>El archivo como lo dejó otro programa ya está entre las versiones, o no hace falta.</summary>
    private bool _kept;

    private ProjectFile(string path, bool isNew)
    {
        Path = System.IO.Path.GetFullPath(path);
        if (IsProject(path))
        {
            var id = Guid.NewGuid().ToString("N");
            _folder = System.IO.Path.Combine(OpenFolder, id);
            Owners[_folder] = Path;
            Directory.CreateDirectory(OpenFolder);

            // Antes que la carpeta: sin él, otra ventana que arranca la tomaría por una abandonada y la borraría.
            _inUse = new FileStream(_folder + ".lock", FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            Directory.CreateDirectory(_folder);
        }

        if (isNew && IsProject(path))
        {
            _kept = true;
            return;
        }

        try
        {
            Index = File.Exists(Archive) ? ReadIndex(Archive) : ProjectIndex.Empty;
        }
        catch (Exception exception) when (!IsProject(path) && exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // Un historial que no se puede leer no impide abrir el archivo.
            (_damaged, _unread) = exception is InvalidDataException ? (true, false) : (false, true);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>El historial está dañado o es de una versión más nueva: antes de empezar otro se aparta.</summary>
    private bool _damaged;

    /// <summary>El historial no se dejó leer al abrir, porque lo usaba otro programa: se lee antes de escribirlo, para no perder sus versiones.</summary>
    private bool _unread;

    private void ReadAgain()
    {
        if (!_unread)
        {
            return;
        }

        try
        {
            Index = (File.Exists(Archive) ? ReadIndex(Archive) : ProjectIndex.Empty) with { Comments = Index.Comments };
        }
        catch (InvalidDataException)
        {
            _damaged = true;
        }

        _unread = false;
    }

    /// <summary>Dónde se guardan las versiones de los archivos que no son proyectos.</summary>
    internal static string HistoryFolder { get; set; } = System.IO.Path.Combine(UserFolder.Local, "Historial");

    /// <summary>Dónde están, mientras se usan, los documentos y las imágenes de los proyectos abiertos.</summary>
    private static string OpenFolder => System.IO.Path.Combine(HistoryFolder, "Abiertos");

    /// <summary>La ruta del archivo que ve quien lo usa.</summary>
    public string Path { get; private set; }

    /// <summary>El archivo que leen y escriben los formatos: el mismo o, en un proyecto, el que lleva dentro.</summary>
    public string DocumentPath => _folder is null ? Path : System.IO.Path.Combine(_folder, Index.Document ?? "documento");

    /// <summary>Los proyectos abiertos, por la carpeta donde están sus documentos.</summary>
    private static readonly ConcurrentDictionary<string, string> Owners = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>El archivo que ve quien usa ese documento: el mismo o, si está dentro de un proyecto abierto, el proyecto.</summary>
    public static string? OwnerOf(string? document) =>
        document is not null && System.IO.Path.GetDirectoryName(document) is { } folder && Owners.TryGetValue(folder, out var project) ? project : document;

    public ProjectIndex Index { get; private set; } = ProjectIndex.Empty;

    /// <summary>Dónde están las versiones: en el proyecto o, si no lo es, en este equipo.</summary>
    private string Archive => _folder is not null ? Path : HistoryOf(Path);

    public static bool IsProject(string name) => System.IO.Path.GetExtension(name).Equals(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Abre un archivo del disco. Las excepciones son las de no poder leerlo.</summary>
    public static ProjectFile Open(string path)
    {
        var file = new ProjectFile(path, isNew: false);
        if (file._folder is { } folder)
        {
            try
            {
                Extract(path, folder);
                if (file.Index.Document is null || !File.Exists(file.DocumentPath))
                {
                    throw new InvalidDataException("el proyecto no tiene documento dentro.");
                }
            }
            catch
            {
                file.Dispose();
                throw;
            }
        }

        return file;
    }

    /// <summary>Un archivo que se va a guardar por primera vez en <paramref name="path"/>, con las versiones de <paramref name="from"/> si viene de otro.</summary>
    public static ProjectFile New(string path, ProjectFile? from = null)
    {
        var file = new ProjectFile(path, isNew: true) { _source = from is { _damaged: false } ? from.Archive : null };
        if (from is not null)
        {
            file.Index = file.Index with { Versions = [.. from.Index.Versions.Concat(file.Index.Versions).DistinctBy(v => (v.Id, v.Date))] }; // Las dos copias pueden venir de la misma.
            TexSettings.Follow(from.Path, file.Path);
        }

        return file;
    }

    /// <summary>De dónde copiar las partes de las versiones que venían de otro archivo; <c>null</c> tras guardarlas.</summary>
    private string? _source;

    /// <summary>Lee solo el documento de un proyecto, para enseñarlo.</summary>
    public static Document Read(string path)
    {
        using var file = Open(path);
        return file.Load();
    }

    public Document Load() => DocumentFile.Load(DocumentPath);

    /// <summary>
    /// Guarda el documento y la versión que queda. Antes de escribir por primera vez en un archivo que no hizo TeXSync, lo
    /// conserva tal como estaba: lo editado se vuelve a escribir, y algo que TeXSync no entienda se perdería sin remedio.
    /// </summary>
    /// <param name="version">Nombre de la versión; <c>null</c> si es otro guardado más.</param>
    /// <param name="automatic">Se guarda solo: sin poder conservar el original no se escribe encima.</param>
    /// <returns>Avisos de lo que no cabe en el formato.</returns>
    public ImmutableArray<string> Save(Document document, ImmutableArray<SideComment> comments, string author, string? version = null, bool marked = false, bool automatic = false)
    {
        lock (_gate)
        {
            var fresh = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            KeepOriginal(document, fresh, automatic);
            Index = Index with { Comments = comments };
            if (_folder is not null)
            {
                Index = Index with { Document = "documento" + DocumentFile.ExtensionFor(DocumentFile.FormatOf(Path, document), document) };
            }

            var warnings = DocumentFile.Save(document, DocumentPath);
            try
            {
                ReadAgain();
                Add(document, fresh, author, version, marked);
                Write(fresh);
            }
            catch (Exception exception) when (_folder is null && version is null && exception is IOException or UnauthorizedAccessException)
            {
                // El archivo sí quedó guardado: solo falta esta versión.
            }

            return warnings;
        }
    }

    /// <summary>Guarda los comentarios que van fuera del documento, sin tocarlo.</summary>
    public void SaveComments(ImmutableArray<SideComment> comments)
    {
        lock (_gate)
        {
            ReadAgain();
            Index = Index with { Comments = comments };
            Write([]);
        }
    }

    /// <summary>La carpeta de los archivos del documento: la del proyecto o la que lo contiene.</summary>
    public string Home => _folder ?? System.IO.Path.GetDirectoryName(Path)!;

    /// <summary>La carpeta es de un proyecto y no de quien lo usa.</summary>
    public bool IsOwner => _folder is not null;

    /// <summary>Copia un archivo junto al documento; si ya hay uno con ese nombre, con otro.</summary>
    public void AddFile(string source)
    {
        if (!string.Equals(System.IO.Path.GetFullPath(source), System.IO.Path.Combine(Home, System.IO.Path.GetFileName(source)), StringComparison.OrdinalIgnoreCase))
        {
            Change(() => File.Copy(source, Free(System.IO.Path.GetFileName(source))));
        }
    }

    /// <summary>Escribe un archivo nuevo junto al documento; si ya hay uno igual, vale ese, y si es otro, con otro nombre.</summary>
    /// <returns>Su nombre.</returns>
    public string AddFile(string name, byte[] content)
    {
        var target = Free(name, content);
        if (!File.Exists(target))
        {
            Change(() => File.WriteAllBytes(target, content));
        }

        return System.IO.Path.GetFileName(target);
    }

    /// <summary>Un sitio libre junto al documento para un archivo con ese nombre, o el que ya tiene ese contenido.</summary>
    private string Free(string file, byte[]? content = null)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(file);
        var extension = System.IO.Path.GetExtension(file);
        var target = System.IO.Path.Combine(Home, name + extension);
        for (var i = 2; File.Exists(target) && (content is null || !File.ReadAllBytes(target).AsSpan().SequenceEqual(content)); i++)
        {
            target = System.IO.Path.Combine(Home, $"{name}-{i}{extension}");
        }

        return target;
    }

    /// <summary>Escribe un archivo de texto del documento.</summary>
    public void WriteFile(string relative, string text) => Change(() => File.WriteAllText(Inside(Home, relative), text));

    public void RenameFile(string relative, string name)
    {
        if (name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0)
        {
            throw new ArgumentException("un nombre de archivo no puede llevar \\ / : * ? \" < > |");
        }

        Change(() => File.Move(Inside(Home, relative), System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Inside(Home, relative))!, name)));
    }

    /// <summary>Quita un archivo del proyecto. Las versiones anteriores lo conservan.</summary>
    public void DeleteFile(Document document, string relative, string author)
    {
        if (!IsOwner)
        {
            return;
        }

        lock (_gate)
        {
            var fresh = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            Add(document, fresh, author, null, marked: false);
            File.Delete(Inside(Home, relative));
            Write(fresh);
        }
    }

    /// <summary>Cambia los archivos y, si son de un proyecto, lo guarda con ellos.</summary>
    private void Change(Action change)
    {
        lock (_gate)
        {
            change();
            if (_folder is not null && File.Exists(Path))
            {
                Write([]);
            }
        }
    }

    /// <summary>El documento como estaba en una versión.</summary>
    public Document Load(SavedVersion version)
    {
        var folder = System.IO.Path.Combine(OpenFolder, Guid.NewGuid().ToString("N"));
        try
        {
            lock (_gate)
            {
                Restore(version, folder);
            }

            return DocumentFile.Load(System.IO.Path.Combine(folder, version.File));
        }
        finally
        {
            TryDelete(folder);
        }
    }

    /// <summary>Cambia de nombre o de carpeta; las versiones van con él.</summary>
    public void Move(string target)
    {
        lock (_gate)
        {
            var archive = Archive;
            File.Move(Path, target);
            var before = Path;
            Path = System.IO.Path.GetFullPath(target);
            if (_folder is not null)
            {
                Owners[_folder] = Path;
            }

            TexSettings.Follow(before, Path);
            if (_folder is null && File.Exists(archive))
            {
                File.Move(archive, Archive, overwrite: true);
            }
        }
    }

    public void Dispose()
    {
        if (_folder is not null)
        {
            Owners.TryRemove(_folder, out _);
            TryDelete(_folder);
            _inUse?.Dispose();
        }
    }

    /// <summary>Borra lo que dejaron abierto las ventanas que se cerraron de golpe.</summary>
    public static void CleanUp()
    {
        if (!Directory.Exists(OpenFolder))
        {
            return;
        }

        foreach (var folder in Directory.EnumerateDirectories(OpenFolder).ToList())
        {
            try
            {
                File.Delete(folder + ".lock"); // Si sigue abierto en otra ventana, no se puede borrar.
                TryDelete(folder);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    // ---- Versiones ----

    private void KeepOriginal(Document document, Dictionary<string, byte[]> fresh, bool automatic)
    {
        if (_kept || !File.Exists(DocumentPath))
        {
            _kept = true;
            return;
        }

        try
        {
            ReadAgain();
            var parts = Split(document, fresh);
            if (Index.Versions.IsEmpty || !Same(Index.Versions[0].Parts, parts))
            {
                var date = new DateTimeOffset(File.GetLastWriteTime(DocumentPath));
                Index = Index with { Versions = Index.Versions.Insert(0, new SavedVersion(NewId(), date, date, string.Empty, SavedVersion.Opened, false, System.IO.Path.GetFileName(DocumentPath), parts)) };
                Write(fresh);
            }

            _kept = true;
        }
        catch (Exception exception) when (!automatic && exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // Quien pide guardar, guarda: se volverá a intentar en la siguiente.
        }
    }

    private void Add(Document document, Dictionary<string, byte[]> fresh, string author, string? name, bool marked)
    {
        var parts = Split(document, fresh);
        var now = DateTimeOffset.Now;
        var versions = Index.Versions;
        var last = versions.IsEmpty ? null : versions[0];
        var file = System.IO.Path.GetFileName(DocumentPath);
        if (last is not null && Same(last.Parts, parts))
        {
            if (name is null || last.Name == SavedVersion.Opened)
            {
                if (name is null)
                {
                    return;
                }
            }
            else
            {
                Index = Index with { Versions = versions.SetItem(0, last with { Name = name, Marked = marked, Date = now }) };
                return;
            }
        }

        var version = new SavedVersion(NewId(), now, now, author, name ?? SavedVersion.Own, marked, file, parts);
        versions = name is null && last is { Marked: false, Name: SavedVersion.Own } && last.Author == author && now - last.Since < SameVersion
            ? versions.SetItem(0, version with { Id = last.Id, Since = last.Since })
            : versions.Insert(0, version);

        // La más vieja es el original, así que se queda.
        while (versions.Length > MostVersions && versions.Skip(1).SkipLast(1).LastOrDefault(v => !v.Marked) is { } old)
        {
            versions = versions.Remove(old);
        }

        Index = Index with { Versions = versions };
    }

    private static bool Same(ImmutableArray<VersionPart> a, ImmutableArray<VersionPart> b) => a.SequenceEqual(b);

    private static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Los archivos del documento: todos los de la carpeta de un proyecto, o él y los que usa.</summary>
    private IEnumerable<(string Name, string Path)> Files(Document document)
    {
        var home = _folder ?? System.IO.Path.GetDirectoryName(Path)!;
        var files = _folder is not null ? Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories) : LatexFile.FilesOf(document, Path).Prepend(Path);
        return files.Distinct(StringComparer.OrdinalIgnoreCase).Select(f => (Name: System.IO.Path.GetRelativePath(home, f).Replace('\\', '/'), Path: f)).OrderBy(f => f.Name, StringComparer.Ordinal);
    }

    /// <summary>
    /// Parte los archivos en trozos que se guardan una sola vez: un documento de Office es un ZIP, y entre una versión y
    /// otra casi siempre cambia solo el texto, no sus imágenes.
    /// </summary>
    private ImmutableArray<VersionPart> Split(Document document, Dictionary<string, byte[]> fresh)
    {
        var known = Index.Versions.SelectMany(v => v.Parts).Select(p => p.Hash).ToHashSet(StringComparer.Ordinal);
        var parts = ImmutableArray.CreateBuilder<VersionPart>();
        foreach (var (name, path) in Files(document))
        {
            if (!Packages.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            {
                Take(name, File.ReadAllBytes(path));
                continue;
            }

            using var package = ZipFile.OpenRead(path);
            foreach (var entry in package.Entries.Where(e => !e.FullName.EndsWith('/')))
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                Take(name + PackageMark + entry.FullName, buffer.ToArray());
            }
        }

        return parts.ToImmutable();

        void Take(string name, byte[] content)
        {
            var hash = Convert.ToHexStringLower(SHA256.HashData(content));
            parts.Add(new VersionPart(name, hash));
            if (!known.Contains(hash) && !fresh.ContainsKey(hash))
            {
                using var packed = new MemoryStream();
                using (var gzip = new GZipStream(packed, CompressionLevel.Fastest))
                {
                    gzip.Write(content);
                }

                fresh[hash] = packed.ToArray();
            }
        }
    }

    /// <summary>Vuelve a escribir en una carpeta los archivos de una versión.</summary>
    private void Restore(SavedVersion version, string folder)
    {
        using var archive = ZipFile.OpenRead(Archive);
        foreach (var file in version.Parts.GroupBy(p => p.Name.Split(PackageMark)[0]))
        {
            var target = Inside(folder, file.Key);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            using var output = File.Create(target);
            if (file.First().Name == file.Key)
            {
                Copy(file.First(), output);
                continue;
            }

            using var package = new ZipArchive(output, ZipArchiveMode.Create);
            foreach (var part in file)
            {
                using var entry = package.CreateEntry(part.Name[(file.Key.Length + PackageMark.Length)..], CompressionLevel.Fastest).Open();
                Copy(part, entry);
            }
        }

        void Copy(VersionPart part, Stream output)
        {
            var entry = archive.GetEntry(PartFolder + part.Hash) ?? throw new InvalidDataException("a esa versión le falta una de sus partes.");
            using var gzip = new GZipStream(entry.Open(), CompressionMode.Decompress);
            gzip.CopyTo(output);
        }
    }

    // ---- El archivo ----

    private static string HistoryOf(string path)
    {
        var key = OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
        return System.IO.Path.Combine(HistoryFolder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32] + Extension);
    }

    private static ProjectIndex ReadIndex(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        var entry = zip.GetEntry(IndexEntry) ?? throw new InvalidDataException("no es un proyecto de TeXSync.");
        using var stream = entry.Open();
        ProjectIndex? index;
        try
        {
            index = JsonSerializer.Deserialize(stream, ProjectJson.Default.ProjectIndex);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("los datos del proyecto están dañados.", exception);
        }

        return index switch
        {
            null => throw new InvalidDataException("los datos del proyecto están dañados."),
            { Format: > CurrentFormat } => throw new InvalidDataException("lo guardó una versión más nueva de TeXSync."),
            _ => index with { Versions = index.Versions.IsDefault ? [] : index.Versions, Comments = index.Comments.IsDefault ? [] : index.Comments },
        };
    }

    private static void Extract(string path, string folder)
    {
        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(DocumentFolder, StringComparison.Ordinal) && !e.FullName.EndsWith('/')))
        {
            var target = Inside(folder, entry.FullName[DocumentFolder.Length..]);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    /// <summary>La ruta de un archivo del proyecto en su carpeta. Un proyecto preparado con mala intención no escribe fuera de ella.</summary>
    private static string Inside(string folder, string name)
    {
        var home = System.IO.Path.GetFullPath(folder) + System.IO.Path.DirectorySeparatorChar;
        var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(home, name));
        return target.StartsWith(home, StringComparison.Ordinal) ? target : throw new InvalidDataException("el proyecto tiene un archivo con una ruta que sale de él.");
    }

    /// <summary>Escribe el archivo aparte y lo mueve al final, para no dejarlo a medias.</summary>
    private void Write(Dictionary<string, byte[]> fresh)
    {
        var target = Archive;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        if (_damaged && File.Exists(target))
        {
            SetAside(target);
        }

        _damaged = false;

        try
        {
            SafeFile.Write(target, output => WriteTo(output, fresh));
        }
        catch (InvalidDataException) when (!Index.Versions.IsEmpty)
        {
            // Las versiones de antes ya no se pueden leer, porque algo dañó el archivo: el documento de ahora se guarda sin ellas.
            foreach (var old in new[] { target, _source }.OfType<string>().Where(File.Exists))
            {
                SetAside(old);
            }

            Index = Index with { Versions = [] };
            SafeFile.Write(target, output => WriteTo(output, []));
        }

        _source = null;
    }

    /// <summary>Guarda una copia de un archivo que no se puede leer, por si alguien la recupera.</summary>
    private static void SetAside(string archive)
    {
        var folder = System.IO.Path.Combine(HistoryFolder, "Dañados");
        Directory.CreateDirectory(folder);
        File.Copy(archive, System.IO.Path.Combine(folder, $"{System.IO.Path.GetFileNameWithoutExtension(archive)}-{NewId()[..8]}{Extension}"));
    }

    private void WriteTo(Stream output, Dictionary<string, byte[]> fresh)
    {
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var stream = zip.CreateEntry(IndexEntry).Open())
            {
                JsonSerializer.Serialize(stream, Index, ProjectJson.Default.ProjectIndex);
            }

            if (_folder is not null)
            {
                foreach (var file in Directory.EnumerateFiles(_folder, "*", SearchOption.AllDirectories))
                {
                    var name = System.IO.Path.GetRelativePath(_folder, file).Replace('\\', '/');
                    zip.CreateEntryFromFile(file, DocumentFolder + name, System.IO.Path.GetExtension(name).ToUpperInvariant() is ".TEX" or ".BIB" ? CompressionLevel.Optimal : CompressionLevel.NoCompression);
                }
            }

            // Las partes ya están comprimidas: se copian tal cual.
            var needed = Index.Versions.SelectMany(v => v.Parts).Select(p => p.Hash).ToHashSet(StringComparer.Ordinal);
            foreach (var (hash, content) in fresh.Where(f => needed.Remove(f.Key)))
            {
                using var stream = zip.CreateEntry(PartFolder + hash, CompressionLevel.NoCompression).Open();
                stream.Write(content);
            }

            foreach (var old in new[] { Archive, _source }.OfType<string>().Where(f => needed.Count > 0 && File.Exists(f)))
            {
                using var from = ZipFile.OpenRead(old);
                foreach (var entry in from.Entries.Where(e => e.FullName.StartsWith(PartFolder, StringComparison.Ordinal) && needed.Remove(e.Name)))
                {
                    using var input = entry.Open();
                    using var stream = zip.CreateEntry(entry.FullName, CompressionLevel.NoCompression).Open();
                    input.CopyTo(stream);
                }
            }
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Lo borrará CleanUp la próxima vez.
        }
    }
}
