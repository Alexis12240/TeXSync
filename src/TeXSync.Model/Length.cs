using System.Globalization;

namespace TeXSync.Model;

/// <summary>
/// Longitud física en EMU (914 400 por pulgada, 12 700 por punto). Es entera para que las medidas
/// importadas (twips, EMU, medios puntos) se conviertan sin redondeo y vuelvan intactas al guardar.
/// </summary>
public readonly record struct Length(long Emu) : IComparable<Length>
{
    public const long EmuPerInch = 914_400;
    public const long EmuPerPoint = 12_700;

    public static Length Zero => default;

    public double Points => Emu / (double)EmuPerPoint;

    public double Inches => Emu / (double)EmuPerInch;

    public static Length FromPoints(double points) => new((long)Math.Round(points * EmuPerPoint));

    public static Length FromInches(double inches) => new((long)Math.Round(inches * EmuPerInch));

    public static Length FromMillimeters(double millimeters) => FromInches(millimeters / 25.4);

    public static Length operator +(Length a, Length b) => new(a.Emu + b.Emu);

    public static Length operator -(Length a, Length b) => new(a.Emu - b.Emu);

    public static Length operator *(Length a, double factor) => new((long)Math.Round(a.Emu * factor));

    public static bool operator <(Length a, Length b) => a.Emu < b.Emu;

    public static bool operator >(Length a, Length b) => a.Emu > b.Emu;

    public static bool operator <=(Length a, Length b) => a.Emu <= b.Emu;

    public static bool operator >=(Length a, Length b) => a.Emu >= b.Emu;

    public int CompareTo(Length other) => Emu.CompareTo(other.Emu);

    public override string ToString() => Points.ToString("0.##", CultureInfo.InvariantCulture) + " pt";
}
