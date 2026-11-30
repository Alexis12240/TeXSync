using System.Text;
using TeXSync.Protocol;
using FigureDefaultsSettings = TeXSync.Core.Models.FigureDefaultsSettings;
using Models = TeXSync.Core.Models;

namespace TeXSync.Interop;

public enum FigurePosition { Left, Center, Right }

public sealed record EquationDisplay(float Width, float Ascent, float Descent, IReadOnlyList<PdfTextRow> Runs);

public abstract record AcademicElement
{
    public uint TextPosition { get; init; }
    public EquationDisplay? MathDisplay { get; init; }
    public sealed record Figure(string Caption, byte[] Image) : AcademicElement
    {
        public string LatexPath { get; init; } = "";
        public WordFigureVisual Visual { get; init; } = new();
        public FigurePosition Alignment { get; init; } = FigurePosition.Center;
    }
    public sealed record Equation(string Expression) : AcademicElement;
    public sealed record Fraction(string Numerator, string Denominator) : AcademicElement;
    public sealed record SquareRoot(string Radicand) : AcademicElement;
    public sealed record Table(IReadOnlyList<IReadOnlyList<string>> Rows) : AcademicElement;
    public sealed record Citation(string Author, string Title, string Year) : AcademicElement
    {
        public string Publication { get; init; } = "";
        public string Identifier { get; init; } = "";
        public string? Key { get; init; }
    }
}

public sealed partial class DocumentSession
{
    public void InsertFigure(string precedingText, string path, string caption) =>
        Insert(new InsertAcademic
        {
            Kind = AcademicKind.Figure, Position = AcademicPosition(precedingText),
            Primary = caption, Path = path,
        });

    public void InsertFigure(string precedingText, string path, string filename, string caption, FigureDefaultsSettings defaults,
        bool preserveFilename = false)
    {
        var item = CreateFigure(path, filename, caption, defaults);
        item.PreserveFigureFilename = preserveFilename;
        item.Position = AcademicPosition(precedingText);
        Insert(item);
    }

    public string InsertLatexFigure(string source, uint offset, string path, string filename, string caption,
        FigureDefaultsSettings defaults) => InsertInSource(source, offset, CreateFigure(path, filename, caption, defaults));

    private static InsertAcademic CreateFigure(string path, string filename, string caption, FigureDefaultsSettings defaults) =>
        new()
        {
            Kind = AcademicKind.Figure,
            Primary = caption,
            Path = path,
            FigureFilename = filename,
            FigureWidthPercent = (byte)Math.Round(defaults.WidthFraction * 100),
            FigurePlacement = defaults.Placement,
            FigureAlignment = defaults.Alignment switch
            {
                Models.FigureAlignment.Left => TeXSync.Protocol.FigureAlignment.Left,
                Models.FigureAlignment.Center => TeXSync.Protocol.FigureAlignment.Center,
                Models.FigureAlignment.Right => TeXSync.Protocol.FigureAlignment.Right,
                _ => throw new ArgumentOutOfRangeException(nameof(defaults)),
            },
        };

    public void InsertClipboardFigure(uint position, byte[] image, byte? widthPercent = null) =>
        Insert(new InsertAcademic
        {
            Kind = AcademicKind.Figure, Position = position, Primary = "Imagen del portapapeles", Image = image,
            FigureWidthPercent = widthPercent ?? 0,
            FigureFilename = widthPercent.HasValue ? $"portapapeles-{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image))[..12].ToLowerInvariant()}.png" : null,
            FigurePlacement = widthPercent.HasValue ? "htbp" : null,
            PreserveFigureFilename = widthPercent.HasValue,
        });

    public void SetFigureAlignment(ulong revision, uint asset, FigurePosition position) =>
        Dispatch(new Payload(new AlignFigure { Revision = revision, Asset = asset,
            Alignment = position switch
            {
                FigurePosition.Left => FigureAlignment.Left,
                FigurePosition.Center => FigureAlignment.Center,
                FigurePosition.Right => FigureAlignment.Right,
                _ => throw new ArgumentOutOfRangeException(nameof(position)),
            } }), static change => change.Revision);

    public void MoveFigureToText(ulong revision, uint asset, uint position) =>
        UpdateFigurePlacement(revision, asset, position);

    public void CropFigure(ulong revision, uint asset, uint left, uint top, uint right, uint bottom) =>
        Dispatch(new Payload(new CropFigure { Revision = revision, Asset = asset, Left = left, Top = top,
            Right = right, Bottom = bottom }), static change => change.Revision);

    public string UpdateLatexProse(string source, uint line, string text) =>
        Dispatch(new Payload(new ReplaceSourceLine { Source = source, Line = line, Text = text }),
            static change => change.Diagnostic is { } diagnostic
                ? throw new InvalidOperationException(diagnostic)
                : change.DocumentText ?? throw UnexpectedPayload());

    public string InsertLatexCitation(string source, uint offset, string author, string title, string year,
        string publication, string identifier) => InsertInSource(source, offset, new InsertAcademic
        {
            Kind = AcademicKind.Citation, Primary = author, Secondary = title, Year = year,
            Publication = publication, Identifier = identifier,
        });

    public string InsertLatexEquation(string source, uint offset, string expression,
        string? denominator, bool squareRoot) => InsertInSource(source, offset, new InsertAcademic
        {
            Kind = denominator is not null ? AcademicKind.Fraction :
                squareRoot ? AcademicKind.SquareRoot : AcademicKind.Equation,
            Primary = expression, Secondary = denominator,
        });

    private string InsertInSource(string source, uint offset, InsertAcademic block) =>
        Dispatch(new Payload(new InsertSourceBlock { Source = source, Offset = offset, Item = block }),
            static change => change.Diagnostic is { } diagnostic
                ? throw new InvalidOperationException(diagnostic)
                : change.DocumentText ?? throw UnexpectedPayload());

    public void InsertEquation(string precedingText, string expression) =>
        Insert(new InsertAcademic
        {
            Kind = AcademicKind.Equation, Position = AcademicPosition(precedingText), Primary = expression,
        });

    public void InsertFraction(string precedingText, string numerator, string denominator) =>
        Insert(new InsertAcademic
        {
            Kind = AcademicKind.Fraction, Position = AcademicPosition(precedingText),
            Primary = numerator, Secondary = denominator,
        });

    public void InsertSquareRoot(string precedingText, string radicand) =>
        Insert(new InsertAcademic
        {
            Kind = AcademicKind.SquareRoot, Position = AcademicPosition(precedingText), Primary = radicand,
        });

    public void InsertCitation(string precedingText, string author, string title, string year,
        string? publication = null, string? identifier = null) =>
        Insert(new InsertAcademic
        {
            Kind = AcademicKind.Citation, Position = AcademicPosition(precedingText),
            Primary = author, Secondary = title, Year = year, Publication = publication, Identifier = identifier,
        });

    public ulong MoveFigure(PdfPreview page, uint asset, float x, float y) =>
        Dispatch(new Payload(new UpdateFigurePlacement { Revision = page.Revision, UsePage = true, Page = page.Page, Asset = asset, X = x, Y = y }),
            static change => change.Revision);

    public RenderedDocument EditCell(ulong revision, uint asset, uint row, uint column, string text) =>
        Dispatch(new Payload(new EditTableCell { Revision = revision, Asset = asset, Row = row, Column = column, Text = text }),
            static change => new RenderedDocument(change.Revision, change.DocumentText ?? throw UnexpectedPayload(), 0, 0, 0));

    public void RemoveAcademicElement(int index) =>
        Dispatch(new Payload(new RemoveAcademic { Index = checked((uint)index) }),
            static change => change.Revision);

    public (int Start, int Length)? LocateLatex(ulong revision, uint start = 0, uint end = 0,
        uint asset = uint.MaxValue, uint row = uint.MaxValue, uint column = 0) =>
        DispatchPayload<(int Start, int Length)?>(new Payload(new LocateSource
        {
            Revision = revision, Start = start, End = end, Asset = asset, Row = row, Column = column,
        }), static response =>
        {
            if (!response.TryGet(out SourceLocation? location))
            {
                throw UnexpectedPayload();
            }
            return location.Found ? (checked((int)location.Start), checked((int)location.Length)) : null;
        });

    public string GetLatexSource() => ReadLatexSource().Source;

    public (ulong Revision, string Source) ReadLatexSource() =>
        Dispatch(new Payload(new ReadLatex()), static change =>
            (change.Revision, change.DocumentText ?? throw UnexpectedPayload()));

    public IReadOnlyList<AcademicElement> ReadAcademicElements() =>
        DispatchPayload(new Payload(new ReadAcademic()), static response =>
        {
            if (!response.TryGet(out AcademicContent? content))
            {
                throw UnexpectedPayload();
            }

            var elements = content.Entries.Select(entry => (entry.Kind switch
            {
                AcademicKind.Figure => (AcademicElement)new AcademicElement.Figure(entry.Primary,
                    entry.Image is { } image ? TakeResponseBytes(image) : throw UnexpectedPayload())
                {
                    LatexPath = entry.LatexPath ?? "",
                    Visual = ReadVisual(entry.Visual),
                    Alignment = entry.FigureAlignment switch
                    {
                        FigureAlignment.Left => FigurePosition.Left,
                        FigureAlignment.Center => FigurePosition.Center,
                        FigureAlignment.Right => FigurePosition.Right,
                        _ => throw UnexpectedPayload(),
                    },
                },
                AcademicKind.Equation => new AcademicElement.Equation(entry.Primary),
                AcademicKind.Fraction => new AcademicElement.Fraction(entry.Primary,
                    entry.Secondary ?? throw UnexpectedPayload()),
                AcademicKind.SquareRoot => new AcademicElement.SquareRoot(entry.Primary),
                AcademicKind.Table => new AcademicElement.Table(Array.AsReadOnly(
                    (entry.Rows ?? throw UnexpectedPayload()).Select(row => (IReadOnlyList<string>)Array.AsReadOnly(row.Cells.ToArray())).ToArray())),
                AcademicKind.Citation => new AcademicElement.Citation(entry.Primary,
                    entry.Secondary ?? throw UnexpectedPayload(), entry.Year ?? throw UnexpectedPayload())
                { Publication = entry.Publication ?? "", Identifier = entry.Identifier ?? "", Key = entry.CitationKey },
                _ => throw UnexpectedPayload(),
            }) with
            {
                TextPosition = entry.Position,
                MathDisplay = entry.MathDisplay is { } display ? new EquationDisplay(
                    display.Width, display.Ascent, display.Descent,
                    Array.AsReadOnly(display.Runs.Select(line => new PdfTextRow(line.Text, line.X, line.Baseline, line.FontSize)).ToArray())) : null,
            }).ToArray();
            return Array.AsReadOnly(elements);
        });

    private void Insert(InsertAcademic command) =>
        Dispatch(new Payload(command), static change => change.Revision);

    // Windows reports cursor offsets in UTF-16. Rust normalizes line breaks and indexes UTF-8.
    private static uint AcademicPosition(string precedingText) =>
        checked((uint)Encoding.UTF8.GetByteCount(
            precedingText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')));
}
