using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using PokeLobby.PokeLocke;
using PokeLobby.Watcher;

namespace PokeLobby.LauncherUi;

internal sealed record NodoMapaRuta(
    string Id,
    string Nombre,
    double U,
    double V,
    string[] Alias,
    bool EsCiudad = false);

internal sealed record ZonaEnfoqueMapa(
    string Nombre,
    double UMin,
    double VMin,
    double UMax,
    double VMax,
    RegionMapa? SubMapa = null);

internal sealed record RegionMapa(
    string Nombre,
    string Subtitulo,
    string ImagenRecurso,
    double AnchoCanvas,
    double AltoCanvas,
    bool EsPixelArt,
    IReadOnlyList<NodoMapaRuta> Nodos,
    IReadOnlyList<ZonaEnfoqueMapa>? ZonasEnfoque = null);

internal static class MapaRegionTracker
{
    public static RegionMapa DetectarRegion(RomEntry? rom)
    {
        var texto = Normalizar($"{rom?.DetectedGame} {rom?.Name} {rom?.RoomName}");
        if (texto.Contains("ultrasol") || texto.Contains("ultraluna") || texto.Contains("usum")
            || texto.Contains("ultra sun") || texto.Contains("ultra moon")
            || texto.Contains("alola") || Regex.IsMatch(texto, @"\b(sol|luna|sun|moon)\b"))
            return Alola;

        if (texto.Contains("heartgold") || texto.Contains("soulsilver") || texto.Contains("johto")
            || Regex.IsMatch(texto, @"\b(oro|plata|cristal|gold|silver|crystal)\b"))
            return Johto;

        if (texto.Contains("esmeralda") || texto.Contains("emerald") || texto.Contains("rubi") || texto.Contains("ruby")
            || texto.Contains("zafiro") || texto.Contains("sapphire") || texto.Contains("hoenn") || texto.Contains("oras"))
            return Hoenn;

        if (texto.Contains("platino") || texto.Contains("platinum") || texto.Contains("diamante") || texto.Contains("diamond")
            || texto.Contains("perla") || texto.Contains("pearl") || texto.Contains("sinnoh") || texto.Contains("bdsp"))
            return Sinnoh;

        if (texto.Contains("negro") || texto.Contains("blanco") || texto.Contains("black") || texto.Contains("white")
            || texto.Contains("teselia") || texto.Contains("unova"))
            return Teselia;

        if (texto.Contains("kalos") || Regex.IsMatch(texto, @"\b(pokemon\s*)?[xy]\b"))
            return Kalos;

        if (texto.Contains("espada") || texto.Contains("escudo") || texto.Contains("sword")
            || texto.Contains("shield") || texto.Contains("galar"))
            return Galar;

        return Kanto;
    }

    public static (
        Dictionary<string, List<EntradaTracker>> PorNodo,
        List<EntradaTracker> Gachapon,
        List<EntradaTracker> Intercambios,
        List<EntradaTracker> OtrasZonas) EmparejarEntradas(
        RegionMapa vistaActual, IReadOnlyList<EntradaTracker> entradas, RegionMapa? regionRaiz = null)
    {
        var mapa = vistaActual.Nodos.ToDictionary(n => n.Id, _ => new List<EntradaTracker>(), StringComparer.Ordinal);
        var gachapon = new List<EntradaTracker>();
        var intercambios = new List<EntradaTracker>();
        var otras = new List<EntradaTracker>();
        var raiz = regionRaiz ?? vistaActual;

        foreach (var e in entradas)
        {
            if (e.Origen == TrackerOrigen.Gachapon)
            {
                gachapon.Add(e);
                continue;
            }
            if (e.Origen == TrackerOrigen.Intercambio && (e.MetLocationId == 0 || e.MetLocationId >= 30000))
            {
                intercambios.Add(e);
                continue;
            }

            var nodo = BuscarNodo(vistaActual, e.Ruta);
            if (nodo is not null)
            {
                mapa[nodo.Id].Add(e);
            }
            else if (ReferenceEquals(vistaActual, raiz) || BuscarNodo(raiz, e.Ruta) is null)
            {
                // Si estamos viendo una sub-isla (p. ej. Melemele), no meter rutas de otras islas en "Otras zonas"
                otras.Add(e);
            }
        }

        return (mapa, gachapon, intercambios, otras);
    }

    public static NodoMapaRuta? BuscarNodo(RegionMapa region, string? rutaTexto)
    {
        var norm = Normalizar(rutaTexto);
        if (string.IsNullOrWhiteSpace(norm)) return null;

        // 1) Coincidencia exacta por nombre o alias
        foreach (var n in region.Nodos)
        {
            if (Normalizar(n.Nombre) == norm) return n;
            foreach (var a in n.Alias)
                if (Normalizar(a) == norm) return n;
        }

        // 2) Número de ruta exacto ("Ruta 1", "Route 1", "Ruta 10 (Monte Hokulani)", etc.)
        var m = Regex.Match(norm, @"\b(?:ruta|route)\s*0*(\d+)\b");
        if (m.Success)
        {
            var num = m.Groups[1].Value;
            foreach (var n in region.Nodos)
            {
                if (Regex.IsMatch(Normalizar(n.Nombre), $@"\b(?:ruta|route)\s*0*{num}\b"))
                    return n;
                foreach (var a in n.Alias)
                    if (Regex.IsMatch(Normalizar(a), $@"\b(?:ruta|route)\s*0*{num}\b"))
                        return n;
            }
        }

        // 3) Coincidencia parcial (ordenado por alias más largo primero para evitar falsos positivos)
        var mejor = region.Nodos
            .SelectMany(n => n.Alias.Append(n.Nombre).Select(a => (Nodo: n, Key: Normalizar(a))))
            .Where(x => x.Key.Length >= 4 && (norm.Contains(x.Key) || x.Key.Contains(norm)))
            .OrderByDescending(x => x.Key.Length)
            .FirstOrDefault();

        return mejor.Nodo;
    }

    private static string Normalizar(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var fd = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(fd.Length);
        foreach (var c in fd)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(c));
        }
        return Regex.Replace(sb.ToString(), @"[\s_\-·()]+", " ").Trim();
    }

    // ═══════════════════════ ALOLA (Sol / Luna / Ultrasol / Ultraluna) ═══════════════════════
    private static readonly RegionMapa AlolaMelemele = new(
        "Alola · Isla Melemele",
        "Pueblo Lilii · Ciudad Hauoli · Colina Ten Carat",
        "assets/maps/alola_melemele.png",
        560, 560, false,
        [
            new("m-lillii", "Pueblo Lilii", 0.42, 0.36, ["Pueblo Lilii", "Iki Town", "Inicial / Regalo"], true),
            new("m-mahalo", "Senda Mahalo", 0.42, 0.26, ["Senda Mahalo", "Mahalo Trail"]),
            new("m-ruinas-guerra", "Ruinas de la Guerra", 0.41, 0.17, ["Ruinas de la Guerra", "Ruins of Conflict"]),
            new("m-r1", "Ruta 1", 0.47, 0.44, ["Ruta 1", "Route 1"]),
            new("m-afueras", "Afueras de Hauoli", 0.57, 0.53, ["Afueras de Hauoli", "Hau'oli Outskirts"]),
            new("m-escuela", "Escuela de Entrenadores", 0.36, 0.47, ["Escuela de Entrenadores", "Escuela Entrenadores", "Trainers' School"]),
            new("m-hauoli", "Ciudad Hauoli", 0.28, 0.54, ["Ciudad Hauoli", "Hau'oli City"], true),
            new("m-playa", "Playa de Big Wave", 0.12, 0.54, ["Playa de Big Wave", "Big Wave Beach", "Playa de Hauoli", "Hau'oli Beachfront"]),
            new("m-r2", "Ruta 2", 0.16, 0.34, ["Ruta 2", "Route 2"]),
            new("m-bayas", "Huerto de Bayas", 0.20, 0.29, ["Huerto de Bayas", "Berry Fields"]),
            new("m-cementerio", "Cementerio de Hauoli", 0.12, 0.24, ["Cementerio de Hauoli", "Hau'oli Cemetery"]),
            new("m-sotobosque", "Cueva Sotobosque", 0.29, 0.19, ["Cueva Sotobosque", "Verdant Cavern"]),
            new("m-r3", "Ruta 3", 0.48, 0.19, ["Ruta 3", "Route 3"]),
            new("m-jardines", "Jardines de Melemele", 0.29, 0.34, ["Jardines de Melemele", "Melemele Meadow"]),
            new("m-unemar", "Gruta Unemar", 0.40, 0.12, ["Gruta Unemar", "Seaward Cave"]),
            new("m-kalae", "Bahía Kalae", 0.46, 0.12, ["Bahía Kalae", "Kala'e Bay"]),
            new("m-tenkarat", "Colina Ten Carat", 0.60, 0.65, ["Colina Ten Carat", "Ten Carat Hill"]),
            new("m-mar", "Mar de Melemele", 0.77, 0.62, ["Mar de Melemele", "Melemele Sea", "Playa de Melemele"]),
        ]);

    private static readonly RegionMapa AlolaAkala = new(
        "Alola · Isla Akala",
        "Ciudad Kantai · Rancho Ohana · Jungla Umbría",
        "assets/maps/alola_akala.png",
        560, 560, false,
        [
            new("ak-kantai", "Ciudad Kantai", 0.20, 0.64, ["Ciudad Kantai", "Heahea City"], true),
            new("ak-kantai-playa", "Playa de Kantai", 0.17, 0.68, ["Playa de Kantai", "Heahea Beach"]),
            new("ak-r4", "Ruta 4", 0.38, 0.56, ["Ruta 4", "Route 4"]),
            new("ak-ohana-p", "Pueblo Ohana", 0.44, 0.47, ["Pueblo Ohana", "Paniola Town"], true),
            new("ak-ohana", "Rancho Ohana", 0.50, 0.37, ["Rancho Ohana", "Paniola Ranch"]),
            new("ak-r5", "Ruta 5", 0.43, 0.31, ["Ruta 5", "Route 5"]),
            new("ak-colina", "Colina Saltagua", 0.30, 0.39, ["Colina Saltagua", "Brooklet Hill"]),
            new("ak-r6", "Ruta 6", 0.49, 0.51, ["Ruta 6", "Route 6"]),
            new("ak-royal", "Avenida Royal", 0.57, 0.48, ["Avenida Royal", "Royal Avenue"]),
            new("ak-estadio", "Estadio Royale", 0.60, 0.42, ["Estadio Royale", "Battle Royal Dome"]),
            new("ak-r7", "Ruta 7", 0.72, 0.44, ["Ruta 7", "Route 7"]),
            new("ak-wela", "Área Volcánica del Wela", 0.60, 0.22, ["Área Volcánica del Wela", "Wela Volcano Park"]),
            new("ak-r8", "Ruta 8", 0.53, 0.08, ["Ruta 8", "Route 8"]),
            new("ak-jungla", "Jungla Umbría", 0.42, 0.24, ["Jungla Umbría", "Lush Jungle"]),
            new("ak-afueras", "Afueras de Akala", 0.70, 0.58, ["Afueras de Akala", "Akala Outskirts"]),
            new("ak-ruinas-vida", "Ruinas de la Vida", 0.76, 0.65, ["Ruinas de la Vida", "Ruins of Life"]),
            new("ak-konikoni", "Ciudad Konikoni", 0.16, 0.88, ["Ciudad Konikoni", "Konikoni City"], true),
            new("ak-r9", "Ruta 9", 0.24, 0.82, ["Ruta 9", "Route 9"]),
            new("ak-recuerdo", "Colina del Recuerdo", 0.32, 0.79, ["Colina del Recuerdo", "Memorial Hill"]),
            new("ak-hano", "Resort Hanohano", 0.62, 0.68, ["Resort Hanohano", "Hano Grand Resort", "Playa Hanohano", "Hano Beach"]),
            new("ak-diglett", "Túnel Diglett", 0.44, 0.65, ["Túnel Diglett", "Diglett's Tunnel"]),
            new("ak-pikachu", "Valle Pikachu", 0.36, 0.68, ["Valle Pikachu", "Pikachu Valley", "Dividing Peak Tunnel"]),
        ]);

    private static readonly RegionMapa AlolaUlaUla = new(
        "Alola · Isla Ula-Ula",
        "Ciudad Malíe · Monte Hokulani · Monte Lanakila",
        "assets/maps/alola_ulaula.png",
        560, 560, false,
        [
            new("u-malie", "Ciudad Malíe", 0.66, 0.29, ["Ciudad Malíe", "Malie City"], true),
            new("u-jardin", "Parque de Malíe", 0.70, 0.32, ["Parque de Malíe", "Jardín de Malíe", "Malie Garden"]),
            new("u-cabo", "Cabo de las Afueras", 0.57, 0.16, ["Cabo de las Afueras", "Outer Cape"]),
            new("u-r10", "Ruta 10", 0.52, 0.28, ["Ruta 10", "Route 10"]),
            new("u-hokulani", "Monte Hokulani", 0.50, 0.21, ["Monte Hokulani", "Mount Hokulani", "Observatorio"]),
            new("u-r11", "Ruta 11", 0.65, 0.37, ["Ruta 11", "Route 11"]),
            new("u-r12", "Ruta 12", 0.86, 0.52, ["Ruta 12", "Route 12"]),
            new("u-rubor", "Monte Rubor", 0.83, 0.42, ["Monte Rubor", "Blush Mountain"]),
            new("u-central", "Central Geotérmica", 0.78, 0.45, ["Central Geotérmica", "Geothermal Power Plant"]),
            new("u-r13", "Ruta 13", 0.72, 0.63, ["Ruta 13", "Route 13"]),
            new("u-haina", "Desierto de Haina", 0.61, 0.49, ["Desierto de Haina", "Haina Desert"]),
            new("u-ruinas-cosecha", "Ruinas de la Cosecha", 0.66, 0.55, ["Ruinas de la Cosecha", "Ruins of Abundance"]),
            new("u-tapu", "Aldea Tapu", 0.39, 0.68, ["Aldea Tapu", "Tapu Village"], true),
            new("u-r14", "Ruta 14", 0.43, 0.75, ["Ruta 14", "Route 14"]),
            new("u-super", "Supermercado Abandonado", 0.41, 0.71, ["Supermercado Abandonado", "Thrifty Megamart"]),
            new("u-r15", "Ruta 15", 0.26, 0.54, ["Ruta 15", "Route 15"]),
            new("u-casa-aether", "Casa Æther", 0.25, 0.50, ["Casa Æther", "Aether House"]),
            new("u-r16", "Ruta 16", 0.28, 0.45, ["Ruta 16", "Route 16"]),
            new("u-jardines", "Jardines de Ula-Ula", 0.31, 0.37, ["Jardines de Ula-Ula", "Ula'ula Meadow"]),
            new("u-lago", "Lago Corosol", 0.35, 0.41, ["Lago Corosol", "Lake of the Sunne"]),
            new("u-lago-umbrio", "Lago Umbrío", 0.35, 0.33, ["Lago Umbrío", "Lake of the Moone"]),
            new("u-r17", "Ruta 17", 0.35, 0.24, ["Ruta 17", "Route 17"]),
            new("u-po", "Pueblo Po", 0.30, 0.12, ["Pueblo Po", "Po Town"], true),
            new("u-mansion", "Mansión Misteriosa", 0.34, 0.17, ["Mansión Misteriosa", "Shady House"]),
            new("u-lanakila", "Monte Lanakila", 0.43, 0.47, ["Monte Lanakila", "Mount Lanakila"]),
            new("u-liga", "Liga Pokémon", 0.45, 0.55, ["Liga Pokémon", "Pokémon League"], true),
            new("u-playa", "Playa de Ula-Ula", 0.25, 0.68, ["Playa de Ula-Ula", "Ula'ula Beach"]),
        ]);

    private static readonly RegionMapa AlolaPoni = new(
        "Alola · Isla Poni",
        "Aldea Marina · Cañón de Poni · Altar del Sol/Luna",
        "assets/maps/alola_poni.png",
        560, 560, false,
        [
            new("p-aldea", "Aldea Marina", 0.37, 0.78, ["Aldea Marina", "Seafolk Village"], true),
            new("p-exeggutor", "Isla Exeggutor", 0.12, 0.72, ["Isla Exeggutor", "Exeggutor Island"]),
            new("p-playa", "Playa de Poni", 0.33, 0.54, ["Playa de Poni", "Poni Beach"]),
            new("p-bosque", "Bosque de Poni", 0.46, 0.58, ["Bosque de Poni", "Poni Wilds"]),
            new("p-paso", "Antiguo Paso de Poni", 0.60, 0.64, ["Antiguo Paso de Poni", "Ancient Poni Path"]),
            new("p-arrecife", "Arrecife de Poni", 0.76, 0.70, ["Arrecife de Poni", "Poni Breaker Coast"]),
            new("p-costa", "Costa de Poni", 0.81, 0.72, ["Costa de Poni", "Poni Coast"]),
            new("p-ruinas-transito", "Ruinas del Tránsito", 0.71, 0.73, ["Ruinas del Tránsito", "Ruins of Hope"]),
            new("p-canon", "Cañón de Poni", 0.52, 0.36, ["Cañón de Poni", "Vast Poni Canyon"]),
            new("p-altar", "Altar del Sol y Luna", 0.57, 0.20, ["Altar del Sol", "Altar de la Luna", "Altar of the Sunne", "Altar of the Moone"]),
            new("p-ultra", "Ultraespacio", 0.54, 0.18, ["Ultraurbe", "Ultraespacio", "Ultra Space", "Ultra Megalopolis"]),
            new("p-llanura", "Llanura de Poni", 0.74, 0.48, ["Llanura de Poni", "Poni Plains"]),
            new("p-prado", "Prado de Poni", 0.83, 0.40, ["Prado de Poni", "Poni Meadow"]),
            new("p-gruta", "Gruta Desenlace", 0.88, 0.33, ["Gruta Desenlace", "Resolution Cave"]),
            new("p-jardines", "Jardines de Poni", 0.77, 0.29, ["Jardines de Poni", "Poni Grove"]),
            new("p-pendiente", "Pendiente de Poni", 0.75, 0.25, ["Pendiente de Poni", "Poni Gauntlet"]),
            new("p-arbol", "Árbol de Combate", 0.79, 0.24, ["Árbol de Combate", "Battle Tree"], true),
        ]);

    private static readonly RegionMapa Alola = new(
        "Alola",
        "Melemele · Akala · Ula-Ula · Poni",
        "assets/maps/alola.png",
        740, 444, false,
        [
            // Melemele
            new("a-lillii", "Pueblo Lilii", 0.35, 0.22, ["Pueblo Lilii", "Iki Town", "Inicial / Regalo"], true),
            new("a-mahalo", "Senda Mahalo", 0.35, 0.18, ["Senda Mahalo", "Mahalo Trail"]),
            new("a-ruinas-guerra", "Ruinas de la Guerra", 0.35, 0.14, ["Ruinas de la Guerra", "Ruins of Conflict"]),
            new("a-r1", "Ruta 1", 0.34, 0.27, ["Ruta 1", "Route 1"]),
            new("a-escuela", "Escuela de Entrenadores", 0.31, 0.25, ["Escuela Entrenadores", "Escuela de Entrenadores", "Trainers' School"]),
            new("a-afueras-h", "Afueras de Hauoli", 0.38, 0.30, ["Afueras de Hauoli", "Hau'oli Outskirts"]),
            new("a-hauoli", "Ciudad Hauoli", 0.30, 0.29, ["Ciudad Hauoli", "Hau'oli City"], true),
            new("a-bigwave", "Playa de Big Wave", 0.27, 0.27, ["Playa de Big Wave", "Big Wave Beach", "Playa de Hauoli", "Hau'oli Beachfront"]),
            new("a-r2", "Ruta 2", 0.29, 0.20, ["Ruta 2", "Route 2"]),
            new("a-bayas", "Huerto de Bayas", 0.30, 0.17, ["Huerto de Bayas", "Berry Fields"]),
            new("a-cementerio", "Cementerio de Hauoli", 0.27, 0.17, ["Cementerio de Hauoli", "Hau'oli Cemetery"]),
            new("a-sotobosque", "Cueva Sotobosque", 0.32, 0.14, ["Cueva Sotobosque", "Verdant Cavern"]),
            new("a-r3", "Ruta 3", 0.39, 0.16, ["Ruta 3", "Route 3"]),
            new("a-jardines-m", "Jardines de Melemele", 0.32, 0.21, ["Jardines de Melemele", "Melemele Meadow"]),
            new("a-unemar", "Gruta Unemar", 0.39, 0.12, ["Gruta Unemar", "Seaward Cave"]),
            new("a-kalae", "Bahía Kalae", 0.41, 0.13, ["Bahía Kalae", "Kala'e Bay"]),
            new("a-tenkarat", "Colina Ten Carat", 0.38, 0.35, ["Colina Ten Carat", "Ten Carat Hill"]),
            new("a-mar-m", "Mar de Melemele", 0.42, 0.33, ["Mar de Melemele", "Melemele Sea", "Playa de Melemele"]),

            // Akala
            new("a-akala", "Ciudad Kantai", 0.58, 0.36, ["Ciudad Kantai", "Heahea City", "Playa de Kantai", "Heahea Beach"], true),
            new("a-r4", "Ruta 4", 0.61, 0.31, ["Ruta 4", "Route 4"]),
            new("a-ohana-p", "Pueblo Ohana", 0.62, 0.26, ["Pueblo Ohana", "Paniola Town"], true),
            new("a-ohana", "Rancho Ohana", 0.64, 0.22, ["Rancho Ohana", "Paniola Ranch"]),
            new("a-r5", "Ruta 5", 0.66, 0.25, ["Ruta 5", "Route 5"]),
            new("a-colina", "Colina Saltagua", 0.60, 0.19, ["Colina Saltagua", "Brooklet Hill"]),
            new("a-r6", "Ruta 6", 0.64, 0.33, ["Ruta 6", "Route 6"]),
            new("a-royal", "Avenida Royal", 0.66, 0.30, ["Avenida Royal", "Royal Avenue"]),
            new("a-estadio", "Estadio Royale", 0.68, 0.28, ["Estadio Royale", "Battle Royal Dome"]),
            new("a-jungla", "Jungla Umbría", 0.65, 0.18, ["Jungla Umbría", "Lush Jungle"]),
            new("a-wela", "Área Volcánica del Wela", 0.69, 0.21, ["Área Volcánica del Wela", "Wela Volcano Park"]),
            new("a-r7", "Ruta 7", 0.70, 0.29, ["Ruta 7", "Route 7"]),
            new("a-hano", "Resort Hanohano", 0.71, 0.34, ["Resort Hanohano", "Hano Grand Resort", "Playa Hanohano", "Hano Beach"]),
            new("a-vela", "Afueras de Akala", 0.70, 0.16, ["Afueras de Akala", "Akala Outskirts"]),
            new("a-ruinas-vida", "Ruinas de la Vida", 0.71, 0.25, ["Ruinas de la Vida", "Ruins of Life"]),
            new("a-r8", "Ruta 8", 0.64, 0.14, ["Ruta 8", "Route 8"]),
            new("a-r9", "Ruta 9", 0.62, 0.41, ["Ruta 9", "Route 9"]),
            new("a-recuerdo", "Colina del Recuerdo", 0.65, 0.41, ["Colina del Recuerdo", "Memorial Hill"]),
            new("a-diglett", "Túnel Diglett", 0.63, 0.38, ["Túnel Diglett", "Diglett's Tunnel"]),
            new("a-konikoni", "Ciudad Konikoni", 0.59, 0.45, ["Ciudad Konikoni", "Konikoni City"], true),
            new("a-pikachu", "Valle Pikachu", 0.68, 0.41, ["Valle Pikachu", "Pikachu Valley", "Dividing Peak Tunnel"]),

            // Paraíso Æther
            new("a-aether", "Paraíso Æther", 0.39, 0.60, ["Paraíso Æther", "Aether Paradise", "Paraíso Aether"], true),

            // Ula-Ula
            new("a-malie", "Ciudad Malíe", 0.89, 0.60, ["Ciudad Malíe", "Malie City"], true),
            new("a-malie-parque", "Parque de Malíe", 0.90, 0.63, ["Parque de Malíe", "Jardín de Malíe", "Malie Garden"]),
            new("a-cabo", "Cabo de las Afueras", 0.85, 0.55, ["Cabo de las Afueras", "Outer Cape"]),
            new("a-r10", "Ruta 10", 0.84, 0.58, ["Ruta 10", "Route 10"]),
            new("a-hokulani", "Monte Hokulani", 0.81, 0.54, ["Monte Hokulani", "Mount Hokulani", "Observatorio"]),
            new("a-r11", "Ruta 11", 0.88, 0.66, ["Ruta 11", "Route 11"]),
            new("a-r12", "Ruta 12", 0.92, 0.70, ["Ruta 12", "Route 12"]),
            new("a-rubor", "Monte Rubor", 0.89, 0.71, ["Monte Rubor", "Blush Mountain"]),
            new("a-central", "Central Geotérmica", 0.91, 0.73, ["Central Geotérmica", "Geothermal Power Plant"]),
            new("a-r13", "Ruta 13", 0.86, 0.77, ["Ruta 13", "Route 13"]),
            new("a-haina", "Desierto de Haina", 0.84, 0.71, ["Desierto de Haina", "Haina Desert"]),
            new("a-ruinas-cosecha", "Ruinas de la Cosecha", 0.86, 0.74, ["Ruinas de la Cosecha", "Ruins of Abundance"]),
            new("a-r14", "Ruta 14", 0.81, 0.80, ["Ruta 14", "Route 14"]),
            new("a-super", "Supermercado Abandonado", 0.79, 0.77, ["Supermercado Abandonado", "Thrifty Megamart"]),
            new("a-tapu", "Aldea Tapu", 0.77, 0.75, ["Aldea Tapu", "Tapu Village"], true),
            new("a-r15", "Ruta 15", 0.76, 0.70, ["Ruta 15", "Route 15"]),
            new("a-casa-aether", "Casa Æther", 0.77, 0.67, ["Casa Æther", "Aether House"]),
            new("a-playa-u", "Playa de Ula-Ula", 0.75, 0.74, ["Playa de Ula-Ula", "Ula'ula Beach"]),
            new("a-r16", "Ruta 16", 0.77, 0.64, ["Ruta 16", "Route 16"]),
            new("a-jardines-u", "Jardines de Ula-Ula", 0.78, 0.60, ["Jardines de Ula-Ula", "Ula'ula Meadow"]),
            new("a-lago-sol", "Lago Corosol", 0.80, 0.62, ["Lago Corosol", "Lake of the Sunne"]),
            new("a-lago-luna", "Lago Umbrío", 0.79, 0.58, ["Lago Umbrío", "Lake of the Moone"]),
            new("a-r17", "Ruta 17", 0.77, 0.55, ["Ruta 17", "Route 17"]),
            new("a-po", "Pueblo Po", 0.77, 0.51, ["Po Town", "Pueblo Po"], true),
            new("a-mansion-u", "Mansión Misteriosa", 0.78, 0.53, ["Mansión Misteriosa", "Shady House"]),
            new("a-lanakila", "Monte Lanakila", 0.82, 0.63, ["Monte Lanakila", "Mount Lanakila"]),
            new("a-liga", "Liga Pokémon", 0.83, 0.66, ["Liga Pokémon", "Pokémon League"], true),

            // Poni
            new("a-aldea", "Aldea Marina", 0.09, 0.53, ["Aldea Marina", "Seafolk Village"], true),
            new("a-exeggutor", "Isla Exeggutor", 0.06, 0.51, ["Isla Exeggutor", "Exeggutor Island"]),
            new("a-poni-playa", "Playa de Poni", 0.10, 0.48, ["Playa de Poni", "Poni Beach"]),
            new("a-poni-bosque", "Bosque de Poni", 0.12, 0.49, ["Bosque de Poni", "Poni Wilds"]),
            new("a-poni-paso", "Antiguo Paso de Poni", 0.14, 0.50, ["Antiguo Paso de Poni", "Ancient Poni Path"]),
            new("a-poni-arrecife", "Arrecife de Poni", 0.17, 0.51, ["Arrecife de Poni", "Poni Breaker Coast"]),
            new("a-poni-costa", "Costa de Poni", 0.18, 0.49, ["Costa de Poni", "Poni Coast"]),
            new("a-poni-llanura", "Llanura de Poni", 0.16, 0.46, ["Llanura de Poni", "Poni Plains"]),
            new("a-poni-prado", "Prado de Poni", 0.18, 0.44, ["Prado de Poni", "Poni Meadow"]),
            new("a-poni-jardines", "Jardines de Poni", 0.17, 0.41, ["Jardines de Poni", "Poni Grove"]),
            new("a-poni-pendiente", "Pendiente de Poni", 0.18, 0.39, ["Pendiente de Poni", "Poni Gauntlet"]),
            new("a-poni-arbol", "Árbol de Combate", 0.19, 0.38, ["Árbol de Combate", "Battle Tree"], true),
            new("a-cañon", "Cañón de Poni", 0.14, 0.43, ["Cañón de Poni", "Vast Poni Canyon"]),
            new("a-gruta", "Gruta Desenlace", 0.18, 0.37, ["Gruta Desenlace", "Resolution Cave"]),
            new("a-altar", "Altar del Sol y Luna", 0.13, 0.38, ["Altar del Sol", "Altar de la Luna", "Altar of the Sunne", "Altar of the Moone"]),
            new("a-ultra", "Ultraespacio", 0.12, 0.35, ["Ultraurbe", "Ultraespacio", "Ultra Space", "Ultra Megalopolis"]),
        ],
        [
            new("Melemele", 0.22, 0.06, 0.49, 0.43, AlolaMelemele),
            new("Akala", 0.51, 0.04, 0.77, 0.52, AlolaAkala),
            new("Paraíso Æther", 0.33, 0.51, 0.46, 0.68),
            new("Ula-Ula", 0.72, 0.46, 0.98, 0.90, AlolaUlaUla),
            new("Poni", 0.02, 0.30, 0.25, 0.60, AlolaPoni),
        ]);

    // ═══════════════════════ KANTO (Rojo Fuego / Verde Hoja / Añil) ═══════════════════════
    private static readonly RegionMapa Kanto = new(
        "Kanto",
        "Pueblo Paleta · Meseta Añil · Archipiélago",
        "assets/maps/kanto.png",
        740, 536, true,
        [
            new("k-paleta", "Pueblo Paleta", 0.26, 0.78, ["Pueblo Paleta", "Pallet Town", "Inicial / Regalo"], true),
            new("k-r1", "Ruta 1", 0.26, 0.69, ["Ruta 1", "Route 1"]),
            new("k-verde", "Ciudad Verde", 0.26, 0.56, ["Ciudad Verde", "Viridian City"], true),
            new("k-r22", "Ruta 22", 0.17, 0.56, ["Ruta 22", "Route 22"]),
            new("k-r23", "Ruta 23", 0.135, 0.45, ["Ruta 23", "Route 23"]),
            new("k-victoria", "Calle Victoria", 0.135, 0.37, ["Calle Victoria", "Victory Road"]),
            new("k-liga", "Meseta Añil", 0.135, 0.28, ["Meseta Añil", "Indigo Plateau", "Liga Pokémon"], true),
            new("k-r2", "Ruta 2", 0.26, 0.49, ["Ruta 2", "Route 2"]),
            new("k-bosque", "Bosque Verde", 0.26, 0.43, ["Bosque Verde", "Viridian Forest"]),
            new("k-plateada", "Ciudad Plateada", 0.27, 0.35, ["Ciudad Plateada", "Pewter City"], true),
            new("k-r3", "Ruta 3", 0.36, 0.34, ["Ruta 3", "Route 3"]),
            new("k-moon", "Mt. Moon", 0.46, 0.30, ["Mt. Moon", "Monte Moon"]),
            new("k-r4", "Ruta 4", 0.56, 0.30, ["Ruta 4", "Route 4"]),
            new("k-celeste", "Ciudad Celeste", 0.66, 0.30, ["Ciudad Celeste", "Cerulean City"], true),
            new("k-cueva-celeste", "Cueva Celeste", 0.62, 0.25, ["Cueva Celeste", "Cerulean Cave"]),
            new("k-r24", "Ruta 24", 0.66, 0.21, ["Ruta 24", "Route 24"]),
            new("k-r25", "Ruta 25", 0.74, 0.18, ["Ruta 25", "Route 25"]),
            new("k-r5", "Ruta 5", 0.66, 0.38, ["Ruta 5", "Route 5"]),
            new("k-azafran", "Ciudad Azafrán", 0.66, 0.47, ["Ciudad Azafrán", "Saffron City"], true),
            new("k-r6", "Ruta 6", 0.66, 0.56, ["Ruta 6", "Route 6"]),
            new("k-carmin", "Ciudad Carmín", 0.66, 0.64, ["Ciudad Carmín", "Vermilion City"], true),
            new("k-diglett", "Cueva Diglett", 0.71, 0.58, ["Cueva Diglett", "Diglett's Cave"]),
            new("k-r11", "Ruta 11", 0.75, 0.64, ["Ruta 11", "Route 11"]),
            new("k-r9", "Ruta 9", 0.74, 0.30, ["Ruta 9", "Route 9"]),
            new("k-r10", "Ruta 10", 0.82, 0.32, ["Ruta 10", "Route 10"]),
            new("k-tunel", "Túnel Roca", 0.82, 0.38, ["Túnel Roca", "Rock Tunnel"]),
            new("k-central", "Central Energía", 0.85, 0.35, ["Central Energía", "Power Plant"]),
            new("k-lavanda", "Pueblo Lavanda", 0.82, 0.47, ["Pueblo Lavanda", "Lavender Town"], true),
            new("k-torre", "Torre Pokémon", 0.85, 0.46, ["Torre Pokémon", "Pokemon Tower"]),
            new("k-r8", "Ruta 8", 0.74, 0.47, ["Ruta 8", "Route 8"]),
            new("k-r7", "Ruta 7", 0.59, 0.47, ["Ruta 7", "Route 7"]),
            new("k-azulona", "Ciudad Azulona", 0.52, 0.47, ["Ciudad Azulona", "Celadon City"], true),
            new("k-r16", "Ruta 16", 0.43, 0.47, ["Ruta 16", "Route 16"]),
            new("k-r17", "Ruta 17 (Camino Bicis)", 0.36, 0.62, ["Ruta 17", "Route 17", "Camino Bicis", "Cycling Road"]),
            new("k-r18", "Ruta 18", 0.46, 0.78, ["Ruta 18", "Route 18"]),
            new("k-fucsia", "Ciudad Fucsia", 0.58, 0.79, ["Ciudad Fucsia", "Fuchsia City"], true),
            new("k-safari", "Zona Safari", 0.58, 0.75, ["Zona Safari", "Safari Zone"]),
            new("k-r12", "Ruta 12", 0.83, 0.56, ["Ruta 12", "Route 12"]),
            new("k-r13", "Ruta 13", 0.81, 0.67, ["Ruta 13", "Route 13"]),
            new("k-r14", "Ruta 14", 0.74, 0.74, ["Ruta 14", "Route 14"]),
            new("k-r15", "Ruta 15", 0.66, 0.79, ["Ruta 15", "Route 15"]),
            new("k-r19", "Ruta 19", 0.58, 0.87, ["Ruta 19", "Route 19"]),
            new("k-espuma", "Islas Espuma", 0.42, 0.91, ["Islas Espuma", "Seafoam Islands"]),
            new("k-r20", "Ruta 20", 0.35, 0.91, ["Ruta 20", "Route 20"]),
            new("k-canela", "Isla Canela", 0.26, 0.91, ["Isla Canela", "Cinnabar Island"], true),
            new("k-mansion", "Mansión Pokémon", 0.23, 0.91, ["Mansión Pokémon", "Pokemon Mansion"]),
            new("k-r21", "Ruta 21", 0.26, 0.84, ["Ruta 21", "Route 21"]),
        ]);

    // ═══════════════════════ JOHTO (HeartGold / SoulSilver) ═══════════════════════
    private static readonly RegionMapa Johto = new(
        "Johto",
        "Pueblo Primavera · Meseta Añil · Kanto",
        "assets/maps/johto.png",
        740, 642, true,
        [
            new("j-primavera", "Pueblo Primavera", 0.89, 0.79, ["Pueblo Primavera", "New Bark Town", "Inicial / Regalo"], true),
            new("j-r29", "Ruta 29", 0.78, 0.79, ["Ruta 29", "Route 29"]),
            new("j-r46", "Ruta 46", 0.79, 0.69, ["Ruta 46", "Route 46"]),
            new("j-cerezo", "Ciudad Cerezo", 0.66, 0.79, ["Ciudad Cerezo", "Cherrygrove City"], true),
            new("j-r30", "Ruta 30", 0.66, 0.64, ["Ruta 30", "Route 30"]),
            new("j-r31", "Ruta 31", 0.64, 0.49, ["Ruta 31", "Route 31"]),
            new("j-oscuro", "Cueva Oscura", 0.69, 0.47, ["Cueva Oscura", "Dark Cave"]),
            new("j-malva", "Ciudad Malva", 0.56, 0.48, ["Ciudad Malva", "Violet City", "Torre Bellsprout"], true),
            new("j-alfa", "Ruinas Alfa", 0.50, 0.55, ["Ruinas Alfa", "Ruins of Alph"]),
            new("j-r32", "Ruta 32", 0.56, 0.68, ["Ruta 32", "Route 32"]),
            new("j-union", "Cueva Unión", 0.56, 0.82, ["Cueva Unión", "Union Cave"]),
            new("j-r33", "Ruta 33", 0.51, 0.91, ["Ruta 33", "Route 33"]),
            new("j-azalea", "Pueblo Azalea", 0.45, 0.93, ["Pueblo Azalea", "Azalea Town"], true),
            new("j-slowpoke", "Pozo Slowpoke", 0.48, 0.91, ["Pozo Slowpoke", "Slowpoke Well"]),
            new("j-encinar", "Encinar", 0.34, 0.93, ["Encinar", "Ilex Forest"]),
            new("j-r34", "Ruta 34", 0.34, 0.80, ["Ruta 34", "Route 34"]),
            new("j-trigal", "Ciudad Trigal", 0.34, 0.66, ["Ciudad Trigal", "Goldenrod City"], true),
            new("j-r35", "Ruta 35", 0.34, 0.53, ["Ruta 35", "Route 35"]),
            new("j-parque", "Parque Nacional", 0.34, 0.44, ["Parque Nacional", "National Park"]),
            new("j-r36", "Ruta 36", 0.44, 0.44, ["Ruta 36", "Route 36"]),
            new("j-r37", "Ruta 37", 0.44, 0.36, ["Ruta 37", "Route 37"]),
            new("j-irisp", "Ciudad Iris", 0.44, 0.28, ["Ciudad Iris", "Ecruteak City"], true),
            new("j-quemada", "Torre Quemada", 0.42, 0.24, ["Torre Quemada", "Burned Tower"]),
            new("j-campana", "Torre Campana", 0.46, 0.24, ["Torre Campana", "Bell Tower", "Tin Tower"]),
            new("j-r38", "Ruta 38", 0.32, 0.29, ["Ruta 38", "Route 38"]),
            new("j-r39", "Ruta 39", 0.22, 0.31, ["Ruta 39", "Route 39"]),
            new("j-olivo", "Ciudad Olivo", 0.15, 0.38, ["Ciudad Olivo", "Olivine City", "Faro"], true),
            new("j-r40", "Ruta 40", 0.13, 0.52, ["Ruta 40", "Route 40"]),
            new("j-r41", "Ruta 41", 0.15, 0.65, ["Ruta 41", "Route 41"]),
            new("j-remolino", "Islas Remolino", 0.15, 0.68, ["Islas Remolino", "Whirl Islands"]),
            new("j-orzuelo", "Ciudad Orquídea", 0.07, 0.72, ["Ciudad Orquídea", "Cianwood City"], true),
            new("j-r47", "Ruta 47", 0.04, 0.60, ["Ruta 47", "Route 47"]),
            new("j-r48", "Ruta 48", 0.04, 0.50, ["Ruta 48", "Route 48"]),
            new("j-safari", "Zona Safari", 0.08, 0.40, ["Zona Safari", "Safari Zone"]),
            new("j-r42", "Ruta 42", 0.54, 0.30, ["Ruta 42", "Route 42"]),
            new("j-mortero", "Monte Mortero", 0.58, 0.26, ["Monte Mortero", "Mt. Mortar"]),
            new("j-caoba", "Pueblo Caoba", 0.68, 0.30, ["Pueblo Caoba", "Mahogany Town"], true),
            new("j-r43", "Ruta 43", 0.68, 0.19, ["Ruta 43", "Route 43"]),
            new("j-furia", "Lago de la Furia", 0.68, 0.08, ["Lago de la Furia", "Lake of Rage"]),
            new("j-r44", "Ruta 44", 0.75, 0.30, ["Ruta 44", "Route 44"]),
            new("j-helada", "Ruta Helada", 0.80, 0.24, ["Ruta Helada", "Ice Path"]),
            new("j-endrino", "Ciudad Endrino", 0.86, 0.30, ["Ciudad Endrino", "Blackthorn City"], true),
            new("j-dragon", "Guarida Dragón", 0.86, 0.23, ["Guarida Dragón", "Dragon's Den"]),
            new("j-r45", "Ruta 45", 0.86, 0.48, ["Ruta 45", "Route 45"]),
            new("j-r27", "Ruta 27", 0.91, 0.78, ["Ruta 27", "Route 27"]),
            new("j-tohjo", "Cataratas Tohjo", 0.94, 0.74, ["Cataratas Tohjo", "Tohjo Falls"]),
            new("j-r26", "Ruta 26", 0.95, 0.57, ["Ruta 26", "Route 26"]),
            new("j-plateado", "Monte Plateado", 0.91, 0.44, ["Monte Plateado", "Mt. Silver"]),
        ]);

    // ═══════════════════════ HOENN (Esmeralda / Rubí / Zafiro / ORAS) ═══════════════════════
    private static readonly RegionMapa Hoenn = new(
        "Hoenn",
        "Villa Raíz · Arrecípolis · Liga Pokémon",
        "assets/maps/hoenn.png",
        740, 534, true,
        [
            new("h-raiz", "Villa Raíz", 0.20, 0.76, ["Villa Raíz", "Littleroot Town", "Inicial / Regalo"], true),
            new("h-r101", "Ruta 101", 0.20, 0.70, ["Ruta 101", "Route 101"]),
            new("h-escaso", "Pueblo Escaso", 0.20, 0.63, ["Pueblo Escaso", "Oldale Town"], true),
            new("h-r103", "Ruta 103", 0.25, 0.54, ["Ruta 103", "Route 103"]),
            new("h-r102", "Ruta 102", 0.16, 0.58, ["Ruta 102", "Route 102"]),
            new("h-petalia", "Ciudad Petalia", 0.11, 0.58, ["Ciudad Petalia", "Petalburg City"], true),
            new("h-r104", "Ruta 104", 0.05, 0.55, ["Ruta 104", "Route 104"]),
            new("h-bosque", "Bosque Petalia", 0.05, 0.48, ["Bosque Petalia", "Petalburg Woods"]),
            new("h-ferrica", "Ciudad Férrica", 0.05, 0.40, ["Ciudad Férrica", "Rustboro City"], true),
            new("h-r115", "Ruta 115", 0.05, 0.29, ["Ruta 115", "Route 115"]),
            new("h-meteoro", "Cascada Meteoro", 0.09, 0.22, ["Cascada Meteoro", "Meteor Falls"]),
            new("h-r116", "Ruta 116", 0.13, 0.39, ["Ruta 116", "Route 116"]),
            new("h-fervergal", "Túnel Fervergal", 0.19, 0.39, ["Túnel Fervergal", "Rusturf Tunnel"]),
            new("h-verdegal", "Pueblo Verdegal", 0.24, 0.43, ["Pueblo Verdegal", "Verdanturf Town", "Verdanturf"], true),
            new("h-r117", "Ruta 117", 0.27, 0.47, ["Ruta 117", "Route 117"]),
            new("h-azuleo", "Pueblo Azuliza", 0.135, 0.87, ["Pueblo Azuliza", "Dewford Town"], true),
            new("h-granito", "Cueva Granito", 0.08, 0.83, ["Cueva Granito", "Granite Cave"]),
            new("h-r106", "Ruta 106", 0.06, 0.82, ["Ruta 106", "Route 106"]),
            new("h-r107", "Ruta 107", 0.19, 0.86, ["Ruta 107", "Route 107"]),
            new("h-r108", "Ruta 108", 0.26, 0.86, ["Ruta 108", "Route 108"]),
            new("h-r109", "Ruta 109", 0.30, 0.77, ["Ruta 109", "Route 109"]),
            new("h-portual", "Ciudad Portual", 0.30, 0.67, ["Ciudad Portual", "Slateport City"], true),
            new("h-r110", "Ruta 110", 0.30, 0.56, ["Ruta 110", "Route 110"]),
            new("h-malvalona", "Ciudad Malvalona", 0.30, 0.44, ["Ciudad Malvalona", "Mauville City"], true),
            new("h-r111", "Ruta 111", 0.33, 0.32, ["Ruta 111", "Route 111"]),
            new("h-ignea", "Senda Ígnea", 0.27, 0.30, ["Senda Ígnea", "Fiery Path"]),
            new("h-r112", "Ruta 112", 0.23, 0.34, ["Ruta 112", "Route 112"]),
            new("h-cenizo", "Monte Cenizo", 0.21, 0.24, ["Monte Cenizo", "Mt. Chimney"]),
            new("h-desfiladero", "Desfiladero", 0.21, 0.30, ["Desfiladero", "Jagged Pass"]),
            new("h-lavacalda", "Pueblo Lavacalda", 0.18, 0.39, ["Pueblo Lavacalda", "Lavaridge Town"], true),
            new("h-r113", "Ruta 113", 0.26, 0.19, ["Ruta 113", "Route 113"]),
            new("h-pardo", "Pueblo Pardal", 0.17, 0.20, ["Pueblo Pardal", "Fallarbor Town"], true),
            new("h-r114", "Ruta 114", 0.12, 0.26, ["Ruta 114", "Route 114"]),
            new("h-r118", "Ruta 118", 0.38, 0.43, ["Ruta 118", "Route 118"]),
            new("h-r119", "Ruta 119", 0.39, 0.32, ["Ruta 119", "Route 119"]),
            new("h-arborada", "Ciudad Arborada", 0.39, 0.21, ["Ciudad Arborada", "Fortree City"], true),
            new("h-r120", "Ruta 120", 0.46, 0.26, ["Ruta 120", "Route 120"]),
            new("h-r121", "Ruta 121", 0.50, 0.31, ["Ruta 121", "Route 121"]),
            new("h-safari", "Zona Safari", 0.48, 0.26, ["Zona Safari", "Safari Zone"]),
            new("h-pirico", "Monte Pírico", 0.48, 0.37, ["Monte Pírico", "Mt. Pyre"]),
            new("h-r122", "Ruta 122", 0.45, 0.38, ["Ruta 122", "Route 122"]),
            new("h-r123", "Ruta 123", 0.41, 0.46, ["Ruta 123", "Route 123"]),
            new("h-calagua", "Ciudad Calagua", 0.54, 0.30, ["Ciudad Calagua", "Lilycove City"], true),
            new("h-r124", "Ruta 124", 0.66, 0.30, ["Ruta 124", "Route 124"]),
            new("h-r125", "Ruta 125", 0.76, 0.27, ["Ruta 125", "Route 125"]),
            new("h-cardumen", "Cueva Cardumen", 0.75, 0.23, ["Cueva Cardumen", "Shoal Cave"]),
            new("h-algaria", "Ciudad Algaria", 0.77, 0.37, ["Ciudad Algaria", "Mossdeep City"], true),
            new("h-arrec", "Arrecípolis", 0.66, 0.49, ["Arrecípolis", "Sootopolis City"], true),
            new("h-r126", "Ruta 126", 0.67, 0.56, ["Ruta 126", "Route 126"]),
            new("h-r127", "Ruta 127", 0.75, 0.53, ["Ruta 127", "Route 127"]),
            new("h-r128", "Ruta 128", 0.79, 0.63, ["Ruta 128", "Route 128"]),
            new("h-oromar", "Pueblo Oromar", 0.57, 0.67, ["Oromar", "Pacifidlog Town"], true),
            new("h-celeste", "Pilar Celeste", 0.64, 0.63, ["Pilar Celeste", "Sky Pillar"]),
            new("h-colosalia", "Ciudad Colosalia", 0.89, 0.64, ["Ciudad Colosalia", "Ever Grande City"], true),
            new("h-victoria", "Calle Victoria", 0.89, 0.61, ["Calle Victoria", "Victory Road"]),
            new("h-liga", "Liga Pokémon", 0.89, 0.57, ["Liga Pokémon", "Pokémon League"], true),
        ]);

    // ═══════════════════════ SINNOH (Diamante / Perla / Platino / BDSP) ═══════════════════════
    private static readonly RegionMapa Sinnoh = new(
        "Sinnoh",
        "Pueblo Hojaverde · Monte Corona · Liga Pokémon",
        "assets/maps/sinnoh.png",
        740, 576, true,
        [
            new("s-hojaverde", "Pueblo Hojaverde", 0.12, 0.87, ["Pueblo Hojaverde", "Twinleaf Town", "Inicial / Regalo"], true),
            new("s-r201", "Ruta 201", 0.14, 0.81, ["Ruta 201", "Route 201"]),
            new("s-veraz", "Lago Veraz", 0.09, 0.78, ["Lago Veraz", "Lake Verity"]),
            new("s-arena", "Pueblo Arena", 0.20, 0.87, ["Pueblo Arena", "Sandgem Town"], true),
            new("s-r202", "Ruta 202", 0.20, 0.81, ["Ruta 202", "Route 202"]),
            new("s-r219", "Ruta 219", 0.20, 0.90, ["Ruta 219", "Route 219"]),
            new("s-r220", "Ruta 220", 0.25, 0.92, ["Ruta 220", "Route 220"]),
            new("s-r221", "Ruta 221", 0.30, 0.92, ["Ruta 221", "Route 221"]),
            new("s-jubileo", "Ciudad Jubileo", 0.17, 0.74, ["Ciudad Jubileo", "Jubilife City"], true),
            new("s-r218", "Ruta 218", 0.10, 0.74, ["Ruta 218", "Route 218"]),
            new("s-canal", "Ciudad Canal", 0.05, 0.72, ["Ciudad Canal", "Canalave City"], true),
            new("s-hierro", "Isla Hierro", 0.12, 0.43, ["Isla Hierro", "Iron Island"]),
            new("s-r203", "Ruta 203", 0.24, 0.74, ["Ruta 203", "Route 203"]),
            new("s-puerta-pirita", "Puerta Pirita", 0.27, 0.74, ["Puerta Pirita", "Oreburgh Gate"]),
            new("s-pirita", "Ciudad Pirita", 0.30, 0.77, ["Ciudad Pirita", "Oreburgh City"], true),
            new("s-r207", "Ruta 207", 0.33, 0.70, ["Ruta 207", "Route 207"]),
            new("s-r204", "Ruta 204", 0.18, 0.67, ["Ruta 204", "Route 204"]),
            new("s-desolada", "Senda Desolada", 0.18, 0.62, ["Senda Desolada", "Ravaged Path"]),
            new("s-aroma", "Pueblo Aromaflor", 0.185, 0.58, ["Pueblo Aromaflor", "Floaroma Town"], true),
            new("s-eolico", "Valle Eólico", 0.25, 0.57, ["Valle Eólico", "Valley Windworks"]),
            new("s-forja", "Forja Fuego", 0.21, 0.49, ["Forja Fuego", "Fuego Ironworks"]),
            new("s-r205", "Ruta 205", 0.23, 0.48, ["Ruta 205", "Route 205"]),
            new("s-bosque", "Bosque Vetusto", 0.28, 0.44, ["Bosque Vetusto", "Eterna Forest"]),
            new("s-mansion", "Vieja Mansión", 0.28, 0.41, ["Vieja Mansión", "Old Chateau"]),
            new("s-vetusta", "Ciudad Vetusta", 0.35, 0.46, ["Ciudad Vetusta", "Eterna City"], true),
            new("s-r206", "Ruta 206", 0.33, 0.58, ["Ruta 206", "Route 206"]),
            new("s-extravio", "Cueva Extravío", 0.37, 0.62, ["Cueva Extravío", "Wayward Cave"]),
            new("s-corona", "Monte Corona", 0.42, 0.54, ["Monte Corona", "Mt. Coronet"]),
            new("s-r208", "Ruta 208", 0.45, 0.69, ["Ruta 208", "Route 208"]),
            new("s-corazon", "Ciudad Corazón", 0.51, 0.69, ["Ciudad Corazón", "Hearthome City"], true),
            new("s-r209", "Ruta 209", 0.57, 0.67, ["Ruta 209", "Route 209"]),
            new("s-perdida", "Torre Perdida", 0.58, 0.62, ["Torre Perdida", "Lost Tower"]),
            new("s-sosiego", "Pueblo Sosiego", 0.60, 0.60, ["Pueblo Sosiego", "Solaceon Town", "Solaceon"], true),
            new("s-r210", "Ruta 210", 0.60, 0.50, ["Ruta 210", "Route 210"]),
            new("s-r215", "Ruta 215", 0.67, 0.54, ["Ruta 215", "Route 215"]),
            new("s-r211", "Ruta 211", 0.42, 0.46, ["Ruta 211", "Route 211"]),
            new("s-celestis", "Pueblo Caelestis", 0.50, 0.46, ["Pueblo Caelestis", "Celestic Town"], true),
            new("s-r216", "Ruta 216", 0.38, 0.25, ["Ruta 216", "Route 216"]),
            new("s-r217", "Ruta 217", 0.36, 0.16, ["Ruta 217", "Route 217"]),
            new("s-puntaneva", "Ciudad Puntaneva", 0.39, 0.07, ["Ciudad Puntaneva", "Snowpoint City"], true),
            new("s-agudeza", "Lago Agudeza", 0.32, 0.09, ["Lago Agudeza", "Lake Acuity"]),
            new("s-rocavelo", "Ciudad Rocavelo", 0.74, 0.55, ["Ciudad Rocavelo", "Veilstone City"], true),
            new("s-r214", "Ruta 214", 0.74, 0.66, ["Ruta 214", "Route 214"]),
            new("s-valor", "Lago Valor", 0.70, 0.73, ["Lago Valor", "Lake Valor"]),
            new("s-r213", "Ruta 213", 0.71, 0.83, ["Ruta 213", "Route 213"]),
            new("s-pradera", "Ciudad Pradera", 0.63, 0.85, ["Ciudad Pradera", "Pastoria City"], true),
            new("s-pantano", "Gran Pantano", 0.63, 0.79, ["Gran Pantano", "Great Marsh"]),
            new("s-r212", "Ruta 212", 0.53, 0.84, ["Ruta 212", "Route 212"]),
            new("s-r222", "Ruta 222", 0.81, 0.79, ["Ruta 222", "Route 222"]),
            new("s-marina", "Ciudad Marina", 0.87, 0.76, ["Ciudad Marina", "Sunyshore City"], true),
            new("s-r223", "Ruta 223", 0.89, 0.65, ["Ruta 223", "Route 223"]),
            new("s-victoria", "Calle Victoria", 0.88, 0.51, ["Calle Victoria", "Victory Road"]),
            new("s-liga", "Liga Pokémon", 0.87, 0.47, ["Liga Pokémon", "Pokémon League"], true),
        ]);

    // ═══════════════════════ TESELIA (Negro / Blanco / N2 / B2) ═══════════════════════
    private static readonly RegionMapa Teselia = new(
        "Teselia",
        "Arce · Porcelana · Mayólica · Liga Pokémon",
        "assets/maps/teselia.png",
        740, 486, true,
        [
            new("t-arcilla", "Pueblo Arcilla", 0.90, 0.93, ["Pueblo Arcilla", "Nuvema Town", "Inicial / Regalo"], true),
            new("t-engobe", "Pueblo Engobe", 0.04, 0.89, ["Pueblo Engobe", "Aspertia City"], true),
            new("t-r19", "Ruta 19", 0.04, 0.81, ["Ruta 19", "Route 19"]),
            new("t-r20", "Ruta 20", 0.10, 0.79, ["Ruta 20", "Route 20"]),
            new("t-rancho", "Rancho Ocre", 0.17, 0.70, ["Rancho Ocre", "Floccesy Ranch"]),
            new("t-r1", "Ruta 1", 0.90, 0.87, ["Ruta 1", "Route 1"]),
            new("t-terraco", "Pueblo Terracota", 0.90, 0.81, ["Pueblo Terracota", "Accumula Town"], true),
            new("t-hormigon", "Ciudad Hormigón", 0.13, 0.75, ["Ciudad Hormigón", "Virbank City", "Virbank"], true),
            new("t-r2", "Ruta 2", 0.89, 0.75, ["Ruta 2", "Route 2"]),
            new("t-gres", "Ciudad Gres", 0.89, 0.69, ["Ciudad Gres", "Striaton City"], true),
            new("t-suenos", "Solar de los Sueños", 0.93, 0.69, ["Solar de los Sueños", "Dreamyard"]),
            new("t-r3", "Ruta 3", 0.84, 0.66, ["Ruta 3", "Route 3"]),
            new("t-manantial", "Cueva Manantial", 0.83, 0.62, ["Cueva Manantial", "Wellspring Cave"]),
            new("t-esmalte", "Ciudad Esmalte", 0.78, 0.70, ["Ciudad Esmalte", "Nacrene City"], true),
            new("t-azulejo", "Bosque Azulejo", 0.66, 0.74, ["Bosque Azulejo", "Pinwheel Forest"]),
            new("t-porcelana", "Ciudad Porcelana", 0.51, 0.78, ["Ciudad Porcelana", "Castelia City", "Cloacas"], true),
            new("t-r4", "Ruta 4", 0.51, 0.66, ["Ruta 4", "Route 4"]),
            new("t-desierto", "Zona Desierto", 0.45, 0.63, ["Zona Desierto", "Desert Resort"]),
            new("t-castillo", "Castillo Ancestral", 0.41, 0.60, ["Castillo Ancestral", "Relic Castle"]),
            new("t-mayolica", "Ciudad Mayólica", 0.51, 0.54, ["Ciudad Mayólica", "Nimbasa City"], true),
            new("t-r5", "Ruta 5", 0.41, 0.55, ["Ruta 5", "Route 5"]),
            new("t-r16", "Ruta 16", 0.59, 0.54, ["Ruta 16", "Route 16"]),
            new("t-perdido", "Bosque Perdido", 0.60, 0.49, ["Bosque Perdido", "Lostlorn Forest"]),
            new("t-fayenza", "Ciudad Fayenza", 0.29, 0.55, ["Ciudad Fayenza", "Driftveil City"], true),
            new("t-almacen", "Almacén Frío", 0.29, 0.63, ["Almacén Frío", "Cold Storage"]),
            new("t-r6", "Ruta 6", 0.26, 0.43, ["Ruta 6", "Route 6"]),
            new("t-electro", "Cueva Electrorroca", 0.24, 0.34, ["Cueva Electrorroca", "Chargestone Cave"]),
            new("t-loza", "Ciudad Loza", 0.14, 0.40, ["Ciudad Loza", "Mistralton City"], true),
            new("t-r7", "Ruta 7", 0.22, 0.28, ["Ruta 7", "Route 7"]),
            new("t-cielos", "Torre de los Cielos", 0.29, 0.22, ["Torre de los Cielos", "Celestial Tower"]),
            new("t-tuerca", "Monte Tuerca", 0.36, 0.27, ["Monte Tuerca", "Twist Mountain"]),
            new("t-teja", "Ciudad Teja", 0.51, 0.25, ["Ciudad Teja", "Icirrus City"], true),
            new("t-duodraco", "Torre Duodraco", 0.51, 0.18, ["Torre Duodraco", "Dragonspiral Tower"]),
            new("t-r8", "Ruta 8", 0.57, 0.25, ["Ruta 8", "Route 8"]),
            new("t-pantanales", "Pantanales de Teja", 0.55, 0.20, ["Pantanales", "Moor of Icirrus"]),
            new("t-caolin", "Ciudad Caolín", 0.72, 0.25, ["Ciudad Caolín", "Opelucid City"], true),
            new("t-r9", "Ruta 9", 0.65, 0.25, ["Ruta 9", "Route 9"]),
            new("t-r11", "Ruta 11", 0.80, 0.28, ["Ruta 11", "Route 11"]),
            new("t-r10", "Ruta 10", 0.65, 0.16, ["Ruta 10", "Route 10"]),
            new("t-r23", "Ruta 23", 0.71, 0.15, ["Ruta 23", "Route 23"]),
            new("t-victoria", "Calle Victoria", 0.67, 0.12, ["Calle Victoria", "Victory Road"]),
            new("t-liga", "Liga Pokémon", 0.65, 0.08, ["Liga Pokémon", "Pokémon League"], true),
            new("t-r12", "Ruta 12", 0.80, 0.25, ["Ruta 12", "Route 12"]),
            new("t-r13", "Ruta 13", 0.89, 0.30, ["Ruta 13", "Route 13"]),
            new("t-arenisca", "Pueblo Arenisca", 0.92, 0.23, ["Pueblo Arenisca", "Undella Town"], true),
            new("t-boquete", "Boquete Gigante", 0.86, 0.17, ["Boquete Gigante", "Giant Chasm"]),
            new("t-r14", "Ruta 14", 0.82, 0.39, ["Ruta 14", "Route 14"]),
            new("t-r15", "Ruta 15", 0.74, 0.39, ["Ruta 15", "Route 15", "Ladera", "Villa"]),
        ]);

    // ═══════════════════════ KALOS (X / Y) ═══════════════════════
    private static readonly RegionMapa Kalos = new(
        "Kalos",
        "Boceto · Luminalia · Liga Pokémon",
        "assets/maps/kalos.png",
        740, 486, false,
        [
            new("x-boceto", "Pueblo Boceto", 0.66, 0.88, ["Pueblo Boceto", "Vaniville Town", "Inicial / Regalo"], true),
            new("x-r1", "Ruta 1", 0.66, 0.84, ["Ruta 1", "Route 1"]),
            new("x-acuarela", "Pueblo Acuarela", 0.66, 0.81, ["Acuarela", "Aquacorde Town", "Aquacorde"], true),
            new("x-r2", "Ruta 2", 0.66, 0.76, ["Ruta 2", "Route 2"]),
            new("x-bosque", "Bosque de Novarte", 0.66, 0.71, ["Bosque de Novarte", "Santalune Forest"]),
            new("x-r3", "Ruta 3", 0.63, 0.60, ["Ruta 3", "Route 3"]),
            new("x-novarte", "Ciudad Novarte", 0.66, 0.63, ["Ciudad Novarte", "Santalune City"], true),
            new("x-r4", "Ruta 4", 0.58, 0.49, ["Ruta 4", "Route 4"]),
            new("x-r22", "Ruta 22", 0.72, 0.62, ["Ruta 22", "Route 22"]),
            new("x-luminalia", "Ciudad Luminalia", 0.52, 0.37, ["Ciudad Luminalia", "Lumiose City"], true),
            new("x-r5", "Ruta 5", 0.46, 0.47, ["Ruta 5", "Route 5"]),
            new("x-vanitas", "Pueblo Vánitas", 0.40, 0.56, ["Pueblo Vánitas", "Camphrier Town"], true),
            new("x-r6", "Ruta 6", 0.37, 0.48, ["Ruta 6", "Route 6"]),
            new("x-palacio", "Palacio Cénit", 0.30, 0.43, ["Palacio Cénit", "Parfum Palace"]),
            new("x-r7", "Ruta 7", 0.33, 0.57, ["Ruta 7", "Route 7"]),
            new("x-gruta", "Gruta Tierra", 0.24, 0.57, ["Gruta Tierra", "Connecting Cave"]),
            new("x-r8", "Ruta 8", 0.23, 0.68, ["Ruta 8", "Route 8"]),
            new("x-petroglifo", "Pueblo Petroglifo", 0.25, 0.77, ["Pueblo Petroglifo", "Ambrette Town", "Ambrette"], true),
            new("x-r9", "Ruta 9", 0.31, 0.78, ["Ruta 9", "Route 9"]),
            new("x-brillante", "Cueva Brillante", 0.36, 0.76, ["Cueva Brillante", "Glittering Cave"]),
            new("x-relieve", "Ciudad Relieve", 0.16, 0.57, ["Ciudad Relieve", "Cyllage City"], true),
            new("x-r10", "Ruta 10", 0.12, 0.50, ["Ruta 10", "Route 10"]),
            new("x-cromlech", "Pueblo Crómlech", 0.08, 0.44, ["Pueblo Crómlech", "Geosenge Town", "Geosenge"], true),
            new("x-r11", "Ruta 11", 0.12, 0.40, ["Ruta 11", "Route 11"]),
            new("x-reflejos", "Cueva Reflejos", 0.17, 0.44, ["Cueva Reflejos", "Reflection Cave"]),
            new("x-yantra", "Ciudad Yantra", 0.15, 0.37, ["Ciudad Yantra", "Shalour City", "Shalour"], true),
            new("x-r12", "Ruta 12", 0.22, 0.31, ["Ruta 12", "Route 12"]),
            new("x-bahia", "Bahía Azul", 0.19, 0.24, ["Bahía Azul", "Azure Bay"]),
            new("x-tempera", "Ciudad Témpera", 0.25, 0.18, ["Ciudad Témpera", "Coumarine City"], true),
            new("x-r13", "Ruta 13", 0.38, 0.29, ["Ruta 13", "Route 13"]),
            new("x-central", "Central de Kalos", 0.33, 0.25, ["Central de Kalos", "Kalos Power Plant"]),
            new("x-r14", "Ruta 14", 0.60, 0.31, ["Ruta 14", "Route 14"]),
            new("x-romantis", "Ciudad Romantis", 0.68, 0.27, ["Ciudad Romantis", "Laverre City"], true),
            new("x-r15", "Ruta 15", 0.76, 0.30, ["Ruta 15", "Route 15"]),
            new("x-r16", "Ruta 16", 0.69, 0.38, ["Ruta 16", "Route 16"]),
            new("x-fresco", "Pueblo Fresco", 0.81, 0.32, ["Fresco", "Dendemille Town"], true),
            new("x-helada", "Caverna Helada", 0.81, 0.23, ["Caverna Helada", "Frost Cavern"]),
            new("x-r17", "Ruta 17", 0.86, 0.38, ["Ruta 17", "Route 17"]),
            new("x-fluxus", "Ciudad Fluxus", 0.91, 0.40, ["Ciudad Fluxus", "Anistar City"], true),
            new("x-r18", "Ruta 18", 0.87, 0.51, ["Ruta 18", "Route 18"]),
            new("x-desenlace", "Cueva Desenlace", 0.82, 0.55, ["Cueva Desenlace", "Terminus Cave"]),
            new("x-mosaico", "Pueblo Mosaico", 0.86, 0.61, ["Mosaico", "Couriway Town"], true),
            new("x-r19", "Ruta 19", 0.82, 0.67, ["Ruta 19", "Route 19"]),
            new("x-fractal", "Ciudad Fractal", 0.81, 0.76, ["Ciudad Fractal", "Snowbelle City"], true),
            new("x-r20", "Ruta 20", 0.74, 0.76, ["Ruta 20", "Route 20"]),
            new("x-errante", "Bosque Errante", 0.71, 0.79, ["Bosque Errante", "Winding Woods"]),
            new("x-villa", "Villa Pokémon", 0.71, 0.85, ["Villa Pokémon", "Pokemon Village"]),
            new("x-r21", "Ruta 21", 0.54, 0.21, ["Ruta 21", "Route 21"]),
            new("x-victoria", "Calle Victoria", 0.51, 0.14, ["Calle Victoria", "Victory Road"]),
            new("x-liga", "Liga Pokémon", 0.51, 0.07, ["Liga Pokémon", "Pokémon League"], true),
        ]);

    // ═══════════════════════ GALAR (Espada / Escudo) ═══════════════════════
    private static readonly RegionMapa Galar = new(
        "Galar",
        "Pueblo Yarda · Área Silvestre · Puntera",
        "assets/maps/galar.jpg",
        420, 820, false,
        [
            new("g-yarda", "Pueblo Yarda", 0.27, 0.70, ["Pueblo Yarda", "Postwick", "Inicial / Regalo"], true),
            new("g-par", "Pueblo Par", 0.25, 0.67, ["Pueblo Par", "Wedgehurst"], true),
            new("g-r1", "Ruta 1", 0.28, 0.64, ["Ruta 1", "Route 1"]),
            new("g-oniria", "Bosque Oniria", 0.20, 0.66, ["Bosque Oniria", "Slumbering Weald"]),
            new("g-r2", "Ruta 2", 0.35, 0.63, ["Ruta 2", "Route 2"]),
            new("g-pist", "Área Silvestre Sur", 0.24, 0.56, ["Área Silvestre", "Wild Area", "Arboleda", "Pradera"]),
            new("g-area", "Área Silvestre Norte", 0.25, 0.50, ["Ojo de Axew", "Gorros", "Espejo del Gigante", "Silla del Gigante", "Cornisa"]),
            new("g-pist2", "Ciudad Pistón", 0.25, 0.45, ["Ciudad Pistón", "Motostoke"], true),
            new("g-r3", "Ruta 3", 0.16, 0.44, ["Ruta 3", "Route 3"]),
            new("g-mina1", "Mina de Galar", 0.11, 0.42, ["Mina de Galar", "Galar Mine"]),
            new("g-r4", "Ruta 4", 0.10, 0.39, ["Ruta 4", "Route 4"]),
            new("g-hoyuelo", "Pueblo Hoyuelo", 0.13, 0.36, ["Pueblo Hoyuelo", "Turffield"], true),
            new("g-r5", "Ruta 5", 0.24, 0.38, ["Ruta 5", "Route 5"]),
            new("g-am", "Pueblo Amura", 0.39, 0.39, ["Pueblo Amura", "Hulbury"], true),
            new("g-mina2", "Mina de Galar n.º 2", 0.33, 0.35, ["Mina de Galar n.º 2", "Galar Mine No. 2"]),
            new("g-r6", "Ruta 6", 0.16, 0.32, ["Ruta 6", "Route 6"]),
            new("g-lumirinto", "Bosque Lumirinto", 0.10, 0.28, ["Bosque Lumirinto", "Glimwood Tangle"]),
            new("g-plie", "Pueblo Plié", 0.11, 0.23, ["Plie", "Ballonlea", "Pueblo Plié"], true),
            new("g-artesa", "Ciudad Artejo", 0.26, 0.31, ["Ciudad Artejo", "Hammerlocke"], true),
            new("g-r7", "Ruta 7", 0.36, 0.32, ["Ruta 7", "Route 7"]),
            new("g-r8", "Ruta 8", 0.38, 0.28, ["Ruta 8", "Route 8"]),
            new("g-auriga", "Pueblo Auriga", 0.43, 0.25, ["Pueblo Auriga", "Circhester"], true),
            new("g-r9", "Ruta 9", 0.45, 0.31, ["Ruta 9", "Route 9"]),
            new("g-cramp", "Pueblo Crampón", 0.48, 0.35, ["Pueblo Crampón", "Spikemuth"], true),
            new("g-r10", "Ruta 10", 0.26, 0.22, ["Ruta 10", "Route 10"]),
            new("g-puntera", "Ciudad Puntera", 0.26, 0.12, ["Ciudad Puntera", "Wyndon"], true),
            new("g-liga", "Liga Pokémon", 0.26, 0.08, ["Liga Pokémon", "Pokémon League", "Estadio"], true),
        ],
        [
            new("Sur / Área Silvestre", 0.00, 0.46, 0.58, 0.76),
            new("Centro (Pistón - Artejo)", 0.00, 0.25, 0.58, 0.50),
            new("Norte (Puntera)", 0.00, 0.00, 0.65, 0.30),
            new("Isla de la Armadura", 0.52, 0.24, 0.98, 0.52),
            new("Nieves de la Corona", 0.00, 0.73, 0.58, 0.99),
        ]);
}
