using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace PokeLobby.LauncherUi;

/// <summary>
/// Caché de sprites de Pokémon para el selector (misma fuente que la app Android: PokeAPI).
/// Si no hay red o el sprite no existe, devuelve null y el hueco se queda sin imagen.
/// </summary>
internal static class SpritesPokemon
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly Dictionary<(int Species, bool Shiny), BitmapImage?> Cache = [];
    private static readonly Dictionary<(int Species, bool Shiny), Task<BitmapImage?>> EnCurso = [];

    public static Task<BitmapImage?> ObtenerAsync(int species, bool shiny = false)
    {
        var clave = (species, shiny);
        if (Cache.TryGetValue(clave, out var enCache)) return Task.FromResult(enCache);
        if (EnCurso.TryGetValue(clave, out var tarea)) return tarea;

        var nueva = DescargarAsync(species, shiny);
        EnCurso[clave] = nueva;
        return nueva;
    }

    private static async Task<BitmapImage?> DescargarAsync(int species, bool shiny)
    {
        BitmapImage? resultado = null;
        try
        {
            var url = shiny
                ? $"https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/shiny/{species}.png"
                : $"https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/{species}.png";
            byte[] bytes;
            try
            {
                bytes = await Http.GetByteArrayAsync(url);
            }
            catch when (shiny)
            {
                bytes = await Http.GetByteArrayAsync($"https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/{species}.png");
            }
            using var ms = new System.IO.MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            resultado = bmp;
        }
        catch
        {
            resultado = null;   // sin red o sprite ausente: hueco sin imagen
        }
        var clave = (species, shiny);
        Cache[clave] = resultado;
        EnCurso.Remove(clave);
        return resultado;
    }
}
