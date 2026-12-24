using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;

namespace TeXSync.Distribution;

/// <summary>Una versión de TeXSync, como <c>0.2.0</c> o <c>0.2.0-preliminar.3</c>, en el orden de SemVer.</summary>
public sealed record AppVersion(int Major, int Minor, int Patch, string Preview = "") : IComparable<AppVersion>
{
    /// <summary>La que se está ejecutando.</summary>
    public static AppVersion Current { get; } =
        TryParse(Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion, out var version) ? version : new(0, 0, 0);

    public bool IsPreview => Preview.Length > 0;

    /// <summary>El canal de donde salen las versiones como esta.</summary>
    public UpdateChannel Channel => IsPreview ? UpdateChannel.Preview : UpdateChannel.Stable;

    /// <summary>Acepta una <c>v</c> delante, como en las etiquetas, y deja fuera lo que sigue a <c>+</c>.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out AppVersion? version)
    {
        version = null;
        if (text is null || text.Length > 80)
        {
            return false;
        }

        var parts = text.TrimStart('v').Split('+')[0].Split('-', 2);
        var numbers = parts[0].Split('.');
        if (numbers.Length != 3 || !Number(numbers[0], out var major) || !Number(numbers[1], out var minor) || !Number(numbers[2], out var patch))
        {
            return false;
        }

        var preview = parts.Length > 1 ? parts[1] : string.Empty;
        if (parts.Length > 1 && preview.Split('.').Any(p => p.Length == 0 || !p.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')))
        {
            return false;
        }

        version = new(major, minor, patch, preview);
        return true;
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var order = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        if (order != 0 || Preview == other.Preview)
        {
            return order;
        }

        // 1.0.0 va después de cualquiera de sus preliminares.
        if (!IsPreview || !other.IsPreview)
        {
            return IsPreview ? -1 : 1;
        }

        var (mine, others) = (Preview.Split('.'), other.Preview.Split('.'));
        for (var i = 0; i < Math.Min(mine.Length, others.Length); i++)
        {
            order = (Number(mine[i], out var a), Number(others[i], out var b)) switch
            {
                (true, true) => a.CompareTo(b),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(mine[i], others[i]),
            };
            if (order != 0)
            {
                return order;
            }
        }

        return mine.Length.CompareTo(others.Length);
    }

    public static bool operator >(AppVersion left, AppVersion right) => left.CompareTo(right) > 0;

    public static bool operator <(AppVersion left, AppVersion right) => left.CompareTo(right) < 0;

    public static bool operator >=(AppVersion left, AppVersion right) => left.CompareTo(right) >= 0;

    public static bool operator <=(AppVersion left, AppVersion right) => left.CompareTo(right) <= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}{(IsPreview ? "-" + Preview : string.Empty)}";

    private static bool Number(string text, out int number) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out number);
}
