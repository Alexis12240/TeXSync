using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;

namespace TeXSync.App;

/// <summary>Las animaciones de la interfaz. Se respeta «Efectos de animación» de Windows: apagados, todo aparece ya en su sitio.</summary>
internal static class Motion
{
    private const uint GetClientAreaAnimation = 0x1042;

    // Los tiempos de toda la interfaz, en milisegundos: lo mismo dura siempre lo mismo, y cuanto más se mueve, más tarda.

    /// <summary>Lo que se va, que ya no interesa, y lo que cambia sin salir de su sitio.</summary>
    public const double Brief = 130;

    /// <summary>Un menú o algo igual de pequeño que aparece.</summary>
    public const double Menu = 180;

    /// <summary>Un panel, la cinta o la hoja, que cambian de sitio.</summary>
    public const double Panel = 260;

    /// <summary>Un cuadro o una pantalla entera.</summary>
    public const double Screen = 300;

    /// <summary>De dónde llega algo pequeño, en píxeles.</summary>
    public const double Near = 8;

    /// <summary>De dónde llega algo grande.</summary>
    public const double Far = 24;

    public static bool Enabled => !OperatingSystem.IsWindows() || !SystemParametersInfo(GetClientAreaAnimation, 0, out var enabled, 0) || enabled != 0;

    /// <summary>
    /// Sin arrancar de golpe: si en los dos primeros cuadros ya se ha hecho casi todo, lo que queda parece un salto, y con uno que
    /// se retrase lo es.
    /// </summary>
    private static readonly SplineEasing Settle = new(0.25, 0.46, 0.3, 1);

    /// <summary>Lo que se espera, como mucho, a que algo se dibuje: con la ventana minimizada no se dibuja nada. Un documento con muchas
    /// imágenes tarda la primera vez, y si se empieza antes, la transición se pierde entera.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1.5);

    /// <summary>Casi transparente: no se nota, pero se dibuja. Por debajo de 0,003 no se dibujaría hasta que hiciera falta.</summary>
    private const float Unseen = 0.004f;

    /// <summary>Algo que acaba de aparecer entra desde un lado, aclarándose.</summary>
    /// <param name="x">Desde cuánto a la derecha llega.</param>
    /// <param name="y">Desde cuánto más abajo.</param>
    /// <param name="delay">Lo que espera, sin verse todavía.</param>
    public static Task EnterAsync(Control? control, double x, double y, double milliseconds, double delay = 0) =>
        FadeAsync(control, new Vector3D(x, y, 0), default, 0, 1, milliseconds, delay);

    /// <summary>Lo mismo para algo que por dentro también se mueve: guardar su imagen solo daría más trabajo.</summary>
    public static Task EnterLiveAsync(Control control, double milliseconds) =>
        FadeAsync(control, default, default, 0, 1, milliseconds, 0, live: true);

    /// <summary>Algo se va, deshaciéndose hacia arriba. Quien llama lo oculta al terminar.</summary>
    public static Task LeaveAsync(Control? control, double y, double milliseconds) => FadeAsync(control, default, new Vector3D(0, y, 0), 1, 0, milliseconds, 0);

    /// <summary>Se va deshaciéndose y se oculta solo. Desde el primer momento no recibe clics, y si vuelve a entrar antes de acabar, se queda.</summary>
    public static async void Vanish(Control control)
    {
        control.IsHitTestVisible = false;
        Vanishing.Add(control);
        await LeaveAsync(control, 0, Brief);
        if (Vanishing.Remove(control))
        {
            control.IsVisible = false;
            control.IsHitTestVisible = true;
        }
    }

    /// <summary>Lo que se está yendo con <see cref="Vanish"/>.</summary>
    private static readonly HashSet<Control> Vanishing = [];

    /// <summary>
    /// Algo que ya está en su sitio nuevo se ve ir hasta él desde el de antes. La maquetación se hace una sola vez y aquí solo se mueve
    /// su imagen. Si aún se movía, sigue desde donde se veía.
    /// </summary>
    /// <param name="from">Dónde se veía su esquina, contado desde donde está ahora.</param>
    /// <param name="scale">Cuánto más grande se veía.</param>
    public static Task CarryAsync(Control control, Vector from, double scale, double milliseconds)
    {
        var now = Now(control) ?? Pose.Rest;
        return MoveAsync(control, new Pose(now.Place + (new Vector3D(from.X, from.Y, 0) * now.Scale), now.Scale * scale, now.Opacity), Pose.Rest, milliseconds);
    }

    /// <summary>Algo que no está donde le toca se va de un sitio a otro, deshaciéndose o no.</summary>
    /// <param name="scale">El tamaño con el que acaba.</param>
    public static Task SlideAsync(Control control, Vector from, Vector to, double milliseconds, bool fades = false, double scale = 1) =>
        MoveAsync(control, new Pose(new Vector3D(from.X, from.Y, 0), 1, 1), new Pose(new Vector3D(to.X, to.Y, 0), scale, fades ? 0 : 1), milliseconds);

    private static async Task MoveAsync(Control control, Pose from, Pose to, double milliseconds)
    {
        if (!Enabled || TopLevel.GetTopLevel(control) is not { IsVisible: true } || ElementComposition.GetElementVisual(control) is not { } visual)
        {
            return;
        }

        var turn = Turns[control] = Turns.GetValueOrDefault(control) + 1;
        Hold(control);
        Courses[control] = new Course(from, to, milliseconds);
        Play(visual, from, from, 1); // Quieto donde se veía hasta que esté dibujado: si no, se saltaría lo que tarde.
        await DrawnAsync(visual.Compositor);
        if (Turns.GetValueOrDefault(control) == turn)
        {
            Courses[control] = new Course(from, to, milliseconds) { Began = Stopwatch.GetTimestamp() };
            FrameLog.Watch($"se coloca {control.Name ?? control.GetType().Name}", milliseconds);
            Play(visual, from, to, milliseconds);
        }

        await EndAsync(control, turn, milliseconds);
    }

    /// <summary>Dónde y cómo se ve algo que se mueve, respecto a su sitio.</summary>
    private readonly record struct Pose(Vector3D Place, double Scale, double Opacity)
    {
        public static readonly Pose Rest = new(default, 1, 1);
    }

    /// <summary>Un movimiento, para saber por dónde va cuando otro lo releva.</summary>
    private sealed record Course(Pose From, Pose To, double Length)
    {
        /// <summary>Cuándo empezó; 0 si aún espera a dibujarse.</summary>
        public long Began { get; init; }

        public Pose Now
        {
            get
            {
                var part = Began == 0 ? 0 : Settle.Ease(Math.Clamp(Stopwatch.GetElapsedTime(Began).TotalMilliseconds / Length, 0, 1));
                return new(From.Place + ((To.Place - From.Place) * part), From.Scale + ((To.Scale - From.Scale) * part), From.Opacity + ((To.Opacity - From.Opacity) * part));
            }
        }
    }

    /// <summary>El movimiento en curso de cada cosa.</summary>
    private static readonly Dictionary<Control, Course> Courses = [];

    private static Pose? Now(Control control) => Courses.GetValueOrDefault(control)?.Now;

    /// <summary>Cuánto se ha apartado de su sitio algo que se mueve, y lo que se ve de ello; <c>null</c> si está quieto.</summary>
    public static (Vector Place, double Opacity)? Drift(Control control) => Now(control) is { } pose ? (new Vector(pose.Place.X, pose.Place.Y), pose.Opacity) : null;

    private static void Play(CompositionVisual visual, Pose from, Pose to, double milliseconds, double delay = 0)
    {
        var length = TimeSpan.FromMilliseconds(milliseconds);
        var opacity = visual.Compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(0, (float)from.Opacity, Settle);
        opacity.InsertKeyFrame(1, (float)to.Opacity, Settle);
        var place = visual.Compositor.CreateVector3DKeyFrameAnimation();
        place.InsertKeyFrame(0, from.Place, Settle);
        place.InsertKeyFrame(1, to.Place, Settle);
        Start("Opacity", opacity);
        Start("Translation", place);
        if (from.Scale != 1 || to.Scale != 1)
        {
            var scale = visual.Compositor.CreateVector3DKeyFrameAnimation();
            scale.InsertKeyFrame(0, new Vector3D(from.Scale, from.Scale, 1), Settle);
            scale.InsertKeyFrame(1, new Vector3D(to.Scale, to.Scale, 1), Settle);
            Start("Scale", scale);
        }

        void Start(string name, KeyFrameAnimation animation)
        {
            animation.Duration = length;
            animation.DelayTime = TimeSpan.FromMilliseconds(delay);
            animation.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            visual.StartAnimation(name, animation);
        }
    }

    /// <summary>Espera a que acabe y suelta lo que se guardó para moverlo.</summary>
    private static async Task EndAsync(Control control, int turn, double milliseconds)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(milliseconds));
        if (Turns.GetValueOrDefault(control) == turn)
        {
            Courses.Remove(control);
        }

        Release(control);
        if (!Held.ContainsKey(control))
        {
            Turns.Remove(control);
        }
    }

    /// <summary>
    /// Oculta unas cosas y dibuja su imagen por adelantado, de una en una para no detener lo que se está moviendo. Después entran con
    /// <see cref="EnterAsync"/> sin hacer esperar a nada; hasta entonces no se dibujan, que en cada cuadro costaría lo mismo que verlas.
    /// </summary>
    /// <param name="parts">Lo que entra, y sus trozos si es mucho para un solo cuadro: cada uno se dibuja en el suyo.</param>
    public static async Task PrepareAsync(params (Control Whole, Control[] Pieces)[] parts)
    {
        if (!Enabled)
        {
            return;
        }

        foreach (var (whole, pieces) in parts)
        {
            if (ElementComposition.GetElementVisual(whole) is { } visual && Ready.Add(whole))
            {
                Hold(whole);
                Stay(visual, 0);
                Pieces[whole] = pieces;
                foreach (var piece in pieces)
                {
                    Hold(piece);
                }
            }
        }

        foreach (var (whole, pieces) in parts)
        {
            if (ElementComposition.GetElementVisual(whole) is not { } visual || !Ready.Contains(whole))
            {
                continue;
            }

            Fade(pieces, 0);
            Stay(visual, Unseen);
            foreach (var piece in pieces)
            {
                if (Ready.Contains(whole))
                {
                    Fade([piece], 1);
                    await DrawnAsync(visual.Compositor);
                }
            }

            Fade(pieces, 1); // Si dejó de hacer falta a medias, que no quede nada sin verse.
            await DrawnAsync(visual.Compositor);
            if (Ready.Contains(whole))
            {
                Stay(visual, 0);
            }
        }

        static void Fade(Control[] pieces, float opacity)
        {
            foreach (var piece in pieces)
            {
                if (ElementComposition.GetElementVisual(piece) is { } visual)
                {
                    Stay(visual, opacity);
                }
            }
        }
    }

    /// <summary>Los trozos de lo que se preparó, que también guardan su imagen.</summary>
    private static readonly Dictionary<Control, Control[]> Pieces = [];

    /// <summary>Se ve entero otra vez, después de haberse deshecho con <see cref="LeaveAsync"/>.</summary>
    public static void Show(Control control)
    {
        if (ElementComposition.GetElementVisual(control) is { } visual)
        {
            Stay(visual, 1);
        }
    }

    /// <summary>Lo que preparó <see cref="PrepareAsync"/> se ve sin más, si no llegó a entrar.</summary>
    public static void ShowPrepared(Control control)
    {
        if (Ready.Remove(control))
        {
            Release(control);
            Show(control);
        }
    }

    /// <summary>Lo que está dibujado y esperando a entrar.</summary>
    private static readonly HashSet<Control> Ready = [];

    /// <summary>Espera a que lo que se acaba de cambiar esté en la pantalla.</summary>
    private static async Task DrawnAsync(Compositor compositor)
    {
        try
        {
            await compositor.RequestCompositionBatchCommitAsync().Rendered.WaitAsync(Patience);
        }
        catch (TimeoutException)
        {
        }
    }

    /// <summary>
    /// Se queda con esa opacidad hasta que otra animación la releve. Dura un instante, y su último valor se queda: mientras corre,
    /// aunque no cambie nada, cada cuadro vuelve a dibujar la imagen guardada de lo que la contiene.
    /// </summary>
    private static void Stay(CompositionVisual visual, float opacity)
    {
        var still = visual.Compositor.CreateScalarKeyFrameAnimation();
        still.Duration = TimeSpan.FromMilliseconds(1);
        still.InsertKeyFrame(0, opacity);
        still.InsertKeyFrame(1, opacity);
        visual.StartAnimation("Opacity", still);
    }

    /// <summary>Hace algo cuando lo que se acaba de cambiar ya se maquetó y se dibujó: antes, la animación empezaría con cuadros perdidos.</summary>
    public static void WhenDrawn(Control control, Action action)
    {
        var frames = 0;
        Frames(control, _ =>
        {
            if (++frames < 2)
            {
                return true;
            }

            ThenAsync();
            return false;
        });

        async void ThenAsync()
        {
            if (ElementComposition.GetElementVisual(control) is { } visual)
            {
                await DrawnAsync(visual.Compositor);
            }

            action();
        }
    }

    private static async Task FadeAsync(Control? control, Vector3D from, Vector3D to, float start, float end, double milliseconds, double delay, bool live = false)
    {
        if (control is not null && end > start && Vanishing.Remove(control))
        {
            control.IsHitTestVisible = true;
        }

        if (control is null || ElementComposition.GetElementVisual(control) is not { } visual)
        {
            return;
        }

        if (!Enabled || TopLevel.GetTopLevel(control) is not { IsVisible: true })
        {
            if (end > start && Gone.Remove(control))
            {
                Play(visual, Pose.Rest, Pose.Rest, 1); // Se fue deshaciéndose y vuelve sin animación.
            }

            return;
        }

        var turn = Turns[control] = Turns.GetValueOrDefault(control) + 1;
        Hold(control, live);
        var first = new Pose(from, 1, start);
        var last = new Pose(to, 1, end);
        if (Now(control) is { } now)
        {
            first = now; // A medio camino: se da la vuelta desde donde se ve.
        }
        else if (!Ready.Remove(control))
        {
            // La animación corre en el hilo de composición, con su propio reloj: maquetar no le quita cuadros, pero lo que tarde en
            // dibujarse la primera vez se lo saltaría. Así que primero se dibuja, casi transparente, y luego empieza.
            Courses[control] = new Course(first, last, milliseconds);
            Stay(visual, Math.Max(start, Unseen));
            await DrawnAsync(visual.Compositor);
        }
        else
        {
            Release(control); // La imagen que guardaba PrepareAsync: ya la guarda esta animación.
        }

        if (Turns.GetValueOrDefault(control) == turn)
        {
            Courses[control] = new Course(first, last, milliseconds) { Began = Stopwatch.GetTimestamp() + (long)(delay * Stopwatch.Frequency / 1000) };
            FrameLog.Watch($"{(end > start ? "entra" : "se va")} {control.Name ?? control.GetType().Name}", milliseconds + delay);
            Play(visual, first, last, milliseconds, delay);
            if (end > start)
            {
                Gone.Remove(control);
            }
            else
            {
                Gone.AddOrUpdate(control, control);
            }
        }

        await EndAsync(control, turn, milliseconds + delay);
    }

    /// <summary>Lo que se deshizo y no ha vuelto: si aparece sin animación, hay que volver a verlo entero.</summary>
    private static readonly ConditionalWeakTable<Control, object> Gone = [];

    /// <summary>Cuál es la última animación de cada cosa: una que esperaba a dibujarse no releva a la que llegó después.</summary>
    private static readonly Dictionary<Control, int> Turns = [];

    /// <summary>Lo que se está moviendo, y cuántas animaciones lo mueven a la vez.</summary>
    private static readonly Dictionary<Control, int> Held = [];

    /// <summary>
    /// Mientras algo se mueve, o se mueve algo que lo tapa o tiene detrás, se dibuja una vez y en cada cuadro se pone esa imagen. Sin
    /// esto, sus letras y sus sombras se vuelven a dibujar cada vez, y en una pantalla de muchos píxeles no da tiempo.
    /// </summary>
    public static void Hold(Control control) => Hold(control, live: false);

    private static void Hold(Control control, bool live)
    {
        Held[control] = Held.GetValueOrDefault(control) + 1;
        if (!live)
        {
            Keep(control, new BitmapCache { SnapsToDevicePixels = true });
        }
    }

    /// <summary>Deshace un <see cref="Hold"/>.</summary>
    public static void Release(Control control)
    {
        var count = Held.GetValueOrDefault(control) - 1;
        if (count > 0)
        {
            Held[control] = count;
        }
        else if (Held.Remove(control))
        {
            Keep(control, null);
            if (Pieces.Remove(control, out var pieces))
            {
                foreach (var piece in pieces)
                {
                    Release(piece);
                }
            }
        }
    }

    /// <summary>
    /// A Avalonia no le basta con cambiar <see cref="Visual.CacheMode"/>: no hace caso hasta que el control se vuelve a dibujar por otra
    /// cosa. Hay que pedírselo.
    /// </summary>
    private static void Keep(Control control, BitmapCache? cache)
    {
        if (cache is null || control.CacheMode is null)
        {
            control.CacheMode = cache;
            control.InvalidateVisual();
        }
    }

    /// <summary>
    /// Llama en cada cuadro con los milisegundos que pasaron, hasta que se le conteste que no. Un cuadro que tardó, como los
    /// primeros de la app, cuenta poco: la animación espera en vez de saltarse un trozo.
    /// </summary>
    public static void Frames(Control control, Func<double, bool> step)
    {
        TimeSpan? last = null;
        Next();

        void Next() => TopLevel.GetTopLevel(control)?.RequestAnimationFrame(now =>
        {
            var elapsed = Math.Clamp((now - (last ?? now)).TotalMilliseconds, 0, 50);
            last = now;
            if (step(elapsed))
            {
                Next();
            }
        });
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint update);
}
