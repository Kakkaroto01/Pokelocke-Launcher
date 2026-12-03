using System;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PokeLobby.LauncherUi;

/// <summary>Tema de acento (16 presets), réplica de <c>AccentThemeService</c> del original.</summary>
public static class TemaAcento
{
    public static readonly string[] Presets =
    [
        "Rojo", "Rosa", "Púrpura", "Índigo", "Azul", "Celeste", "Verde azulado", "Verde",
        "Lima", "Ámbar", "Naranja", "Naranja oscuro", "Marrón", "Gris", "Gris azulado", "Negro"
    ];

    private static int _indice = 0;
    public static int Indice => _indice;

    private static readonly SolidColorBrush[] ColoresCache = Presets.Select(ColorDesdeNombre).ToArray();

    public static void Apply(int indice)
    {
        _indice = Math.Clamp(indice, 0, Presets.Length - 1);
        var color = ColoresCache[_indice];
        Application.Current.Resources["AcentoBrush"] = color;
        Application.Current.Resources["AcentoColor"] = color.Color;
    }

    public static SolidColorBrush ColorDe(int indice) => ColoresCache[Math.Clamp(indice, 0, Presets.Length - 1)];

    private static SolidColorBrush ColorDesdeNombre(string nombre)
    {
        // Colores Material Design aproximados
        return nombre switch
        {
            "Rojo" => new SolidColorBrush(Color.FromRgb(0xEF, 0x53, 0x50)),
            "Rosa" => new SolidColorBrush(Color.FromRgb(0xEC, 0x40, 0x7A)),
            "Púrpura" => new SolidColorBrush(Color.FromRgb(0xAB, 0x47, 0xBC)),
            "Índigo" => new SolidColorBrush(Color.FromRgb(0x7E, 0x57, 0xC2)),
            "Azul" => new SolidColorBrush(Color.FromRgb(0x42, 0xA5, 0xF5)),
            "Celeste" => new SolidColorBrush(Color.FromRgb(0x29, 0xB6, 0xF6)),
            "Verde azulado" => new SolidColorBrush(Color.FromRgb(0x26, 0xA6, 0x9A)),
            "Verde" => new SolidColorBrush(Color.FromRgb(0x66, 0xBB, 0x6A)),
            "Lima" => new SolidColorBrush(Color.FromRgb(0xD4, 0xE1, 0x57)),
            "Ámbar" => new SolidColorBrush(Color.FromRgb(0xFF, 0xCA, 0x28)),
            "Naranja" => new SolidColorBrush(Color.FromRgb(0xFF, 0xA7, 0x26)),
            "Naranja oscuro" => new SolidColorBrush(Color.FromRgb(0xFF, 0x70, 0x43)),
            "Marrón" => new SolidColorBrush(Color.FromRgb(0x8D, 0x6E, 0x63)),
            "Gris" => new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0x9E)),
            "Gris azulado" => new SolidColorBrush(Color.FromRgb(0x78, 0x90, 0x9C)),
            "Negro" => new SolidColorBrush(Color.FromRgb(0x21, 0x21, 0x21)),
            _ => new SolidColorBrush(Colors.White),
        };
    }
}

/// <summary>Tema de fondo (8 presets + imagen/vídeo), réplica de <c>BackgroundThemeService</c> del original.</summary>
public static class TemaFondo
{
    public static readonly string[] Presets =
    [
        "Obsidiana", "Pizarra", "Grafito", "Medianoche", "Bosque", "Terracota", "Vino", "Azul petróleo"
    ];

    private static int _indice = 0;
    public static int Indice => _indice;

    public static ImageBrush? ImagenActual { get; private set; }
    public static MediaPlayer? VideoPlayer { get; private set; }
    public static bool EsVideo => VideoPlayer is not null;

    private static readonly SolidColorBrush[] ColoresCache = Presets.Select(ColorDesdeNombre).ToArray();

    public static void Apply(int indice)
    {
        _indice = Math.Clamp(indice, 0, Presets.Length - 1);
        var color = ColoresCache[_indice];
        Application.Current.Resources["ColorFondo"] = color;
        Application.Current.Resources["ColorFondoBrush"] = color;
    }

    public static SolidColorBrush ColorDe(int indice) => ColoresCache[Math.Clamp(indice, 0, Presets.Length - 1)];

    private static SolidColorBrush ColorDesdeNombre(string nombre)
    {
        return nombre switch
        {
            "Obsidiana" => new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x1F)),
            "Pizarra" => new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x2E)),
            "Grafito" => new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x35)),
            "Medianoche" => new SolidColorBrush(Color.FromRgb(0x0D, 0x1B, 0x2A)),
            "Bosque" => new SolidColorBrush(Color.FromRgb(0x1A, 0x2A, 0x1A)),
            "Terracota" => new SolidColorBrush(Color.FromRgb(0x3D, 0x1E, 0x1A)),
            "Vino" => new SolidColorBrush(Color.FromRgb(0x2A, 0x12, 0x1E)),
            "Azul petróleo" => new SolidColorBrush(Color.FromRgb(0x0F, 0x2C, 0x3A)),
            _ => new SolidColorBrush(Colors.Black),
        };
    }

    /// <summary>Aplica una imagen o vídeo como fondo. null = solo color del preset.</summary>
    public static bool AplicarImagen(string? ruta)
    {
        try
        {
            VideoPlayer?.Stop();
            VideoPlayer?.Close();
            VideoPlayer = null;
            ImagenActual = null;

            if (string.IsNullOrWhiteSpace(ruta))
            {
                Apply(_indice); // vuelve al color sólido
                return true;
            }

            var ext = Path.GetExtension(ruta).ToLowerInvariant();
            if (ext is ".mp4" or ".mkv" or ".webm")
            {
                var player = new MediaPlayer { Volume = 0 };
                player.Open(new Uri(ruta, UriKind.Absolute));
                player.MediaEnded += (_, _) => player.Position = TimeSpan.Zero;
                player.Play();
                VideoPlayer = player;
                var videoBrush = new VideoDrawing { Player = player, Rect = new Rect(0, 0, 1, 1) };
                Application.Current.Resources["ColorFondo"] = new DrawingBrush(videoBrush) { Stretch = Stretch.UniformToFill };
                Application.Current.Resources["ColorFondoBrush"] = new DrawingBrush(videoBrush) { Stretch = Stretch.UniformToFill };
                return true;
            }
            else if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp")
            {
                var bitmap = new BitmapImage(new Uri(ruta, UriKind.Absolute));
                var imgBrush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
                Application.Current.Resources["ColorFondo"] = imgBrush;
                Application.Current.Resources["ColorFondoBrush"] = imgBrush;
                ImagenActual = imgBrush;
                return true;
            }
            return false;
        }
        catch { return false; }
    }

    public static void GuardarAudioVideo(bool conSonido, int volumen)
    {
        if (VideoPlayer is null) return;
        VideoPlayer.Volume = conSonido ? Math.Clamp(volumen, 0, 100) / 100.0 : 0;
    }
}

/// <summary>Sonidos UI sintetizados (hover/click), réplica del original.</summary>
public static class SonidosUi
{
    public static bool Activados { get; set; } = true;

    private static byte[] GenerarTono(float frecuenciaHz, int duracionMs, float volumen = 0.1f)
    {
        var sampleRate = 44100;
        var samples = sampleRate * duracionMs / 1000;
        var bytes = new byte[44 + samples * 2];
        using var ms = new MemoryStream(bytes);
        using var bw = new BinaryWriter(ms);
        // WAV header
        bw.Write("RIFF"u8); bw.Write(bytes.Length - 8); bw.Write("WAVE"u8);
        bw.Write("fmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)1); bw.Write(sampleRate);
        bw.Write(sampleRate * 2); bw.Write((short)2); bw.Write((short)16);
        bw.Write("data"u8); bw.Write(samples * 2);
        for (int i = 0; i < samples; i++)
        {
            var t = (double)i / sampleRate;
            var sample = (short)(volumen * short.MaxValue * Math.Sin(2 * Math.PI * frecuenciaHz * t));
            bw.Write(sample);
        }
        return bytes;
    }

    private static readonly byte[] TonoHover = GenerarTono(1200, 40);
    private static readonly byte[] TonoClick = GenerarTono(800, 60);

    public static void PlayHover()
    {
        if (!Activados) return;
        try
        {
            var ms = new MemoryStream(TonoHover);
            var player = new SoundPlayer(ms);
            player.Play();
        }
        catch { }
    }

    public static void PlayClick()
    {
        if (!Activados) return;
        try
        {
            var ms = new MemoryStream(TonoClick);
            var player = new SoundPlayer(ms);
            player.Play();
        }
        catch { }
    }
}

/// <summary>
/// Configuración del emulador EXTERNO de Switch: delega en <see cref="PokeLobby.PokeLocke.EmuladorSwitchConfig"/>
/// (lógica pura testeable); aquí solo se guarda el estado de la sesión de UI.
/// </summary>
public static class EmuladorSwitch
{
    public const string ArgumentosPorDefecto = PokeLobby.PokeLocke.EmuladorSwitchConfig.ArgumentosPorDefecto;

    public static string Ruta { get; private set; } = "";
    public static string Argumentos { get; private set; } = ArgumentosPorDefecto;

    public static bool EsElLauncher(string? ruta) => PokeLobby.PokeLocke.EmuladorSwitchConfig.EsElLauncher(ruta);

    public static void Cargar(string ruta, string argumentos)
    {
        Ruta = PokeLobby.PokeLocke.EmuladorSwitchConfig.NormalizarRuta(ruta);
        Argumentos = PokeLobby.PokeLocke.EmuladorSwitchConfig.NormalizarArgumentos(argumentos);
    }

    public static void GuardarRuta(string ruta) => Ruta = PokeLobby.PokeLocke.EmuladorSwitchConfig.NormalizarRuta(ruta);
    public static void GuardarArgumentos(string argumentos)
        => Argumentos = PokeLobby.PokeLocke.EmuladorSwitchConfig.NormalizarArgumentos(argumentos);

    public static string ConstruirArgumentos(string rom, string? plantilla = null)
        => PokeLobby.PokeLocke.EmuladorSwitchConfig.ConstruirArgumentos(rom, plantilla ?? Argumentos);

    public static bool Configurado => PokeLobby.PokeLocke.EmuladorSwitchConfig.Configurado(Ruta);
}

/// <summary>
/// Configuración del emulador EXTERNO de 3DS (azahar/Citra): delega en <see cref="PokeLobby.PokeLocke.Emulador3DSConfig"/>
/// (lógica pura testeable); aquí solo se guarda el estado de la sesión de UI.
/// </summary>
public static class Emulador3DS
{
    public const string ArgumentosPorDefecto = PokeLobby.PokeLocke.Emulador3DSConfig.ArgumentosPorDefecto;

    public static string Ruta { get; private set; } = "";
    public static string Argumentos { get; private set; } = ArgumentosPorDefecto;

    public static bool EsElLauncher(string? ruta) => PokeLobby.PokeLocke.Emulador3DSConfig.EsElLauncher(ruta);

    public static void Cargar(string ruta, string argumentos)
    {
        Ruta = PokeLobby.PokeLocke.Emulador3DSConfig.NormalizarRuta(ruta);
        Argumentos = PokeLobby.PokeLocke.Emulador3DSConfig.NormalizarArgumentos(argumentos);
    }

    public static void GuardarRuta(string ruta) => Ruta = PokeLobby.PokeLocke.Emulador3DSConfig.NormalizarRuta(ruta);
    public static void GuardarArgumentos(string argumentos)
        => Argumentos = PokeLobby.PokeLocke.Emulador3DSConfig.NormalizarArgumentos(argumentos);

    public static string ConstruirArgumentos(string rom, string? plantilla = null)
        => PokeLobby.PokeLocke.Emulador3DSConfig.ConstruirArgumentos(rom, plantilla ?? Argumentos);

    public static bool Configurado => PokeLobby.PokeLocke.Emulador3DSConfig.Configurado(Ruta);
}

/// <summary>Detección de consola por extensión (delega en la lógica pura testeable).</summary>
public static class ConsolaDetector
{
    public static string Detectar(string ruta) => PokeLobby.PokeLocke.ConsolaDetector.Detectar(ruta);

    public static readonly string[] Extensiones = PokeLobby.PokeLocke.ConsolaDetector.Extensiones;
}