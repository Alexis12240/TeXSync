namespace TeXSync.App;

/// <summary>
/// Lo que la curva y los temas de la app (<see cref="AppTheme"/>) miran en su configuración: en el instalador aún no hay, así
/// que son los de siempre.
/// </summary>
internal static class Settings
{
    public static event Action<string>? Changed
    {
        add { }
        remove { }
    }

    public static string Theme => AppTheme.System;

    public static string Accent => AppAccent.All[0].Name;
}
