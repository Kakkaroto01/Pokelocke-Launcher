using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PKHeX.Core;
using PokeLobby.PokeLocke;
using PokeLobby.Watcher;

namespace PokeLobby.UsumExpansion;

/// <summary>
/// Punto de entrada del motor USUM Gen7 Expansion (compilado contra el PKHeX.Core.dll de Aqua-0).
/// Todas las firmas públicas usan únicamente tipos BCL para cruzar el AssemblyLoadContext sin fricción.
/// </summary>
public static class UsumExpansionEngine
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    /// <summary>Devuelve los topes reales de especies, movimientos, habilidades y objetos del PKHeX variante.</summary>
    public static (ushort MaxSpecies, ushort MaxMove, int MaxAbility, int MaxItem) DiagnosticoCapacidades()
    {
        var pk7 = new PK7();
        return (pk7.MaxSpeciesID, pk7.MaxMoveID, pk7.MaxAbilityID, Gen7Expansion.MaxItemID);
    }

    /// <summary>Prueba rápida para verificar que PonerHabilidadLibre soporta habilidades > 255 en PK7.</summary>
    public static (bool Ok, int AbilityLeida) ProbarHabilidadAlta(int idHabilidad)
    {
        var pk7 = new PK7 { Species = 1, CurrentLevel = 5 };
        var ok = EfectosCartas.PonerHabilidadLibre(pk7, idHabilidad);
        return (ok, pk7.Ability);
    }

    /// <summary>Lee el save con PKHeX USUM Gen7 Expansion y construye el objeto myTeam para Firebase.</summary>
    public static (Dictionary<string, object?> Equipo, int PartyCount)? ConstruirEquipo(string rutaSave)
    {
        var sav = SaveUtil.GetSaveFile(rutaSave);
        if (sav is null) return null;
        return (EquipoRemoto.Construir(sav), sav.PartyCount);
    }

    /// <summary>Construye el JSON de RosterSnapshot (equipo + cajas sin spoilers) con USUM Gen7 Expansion.</summary>
    public static string? ConstruirRosterSnapshotJson(string rutaSave, string gameName)
    {
        var sav = SaveUtil.GetSaveFile(rutaSave);
        if (sav is null) return null;
        return JsonSerializer.Serialize(RosterSnapshot.Construir(sav, gameName), JsonOpts);
    }

    /// <summary>Sincroniza un TrackerRun contra un .sav usando PKHeX USUM Gen7 Expansion.</summary>
    public static (string RunJson, string DiffJson)? SincronizarTrackerJson(string rutaSave, string runJson)
    {
        var sav = SaveUtil.GetSaveFile(rutaSave);
        if (sav is null) return null;
        var run = JsonSerializer.Deserialize<TrackerRun>(runJson, JsonOpts) ?? new TrackerRun();
        var diff = NuzlockeTrackerService.SincronizarConSave(run, sav);
        return (JsonSerializer.Serialize(run, JsonOpts), JsonSerializer.Serialize(diff, JsonOpts));
    }

    /// <summary>Añade un objeto (Carameloraros, Escamas Corazón…) al save usando PKHeX USUM Gen7 Expansion.</summary>
    public static int DarObjetoBiblioteca(string rutaSave, string nombreIngles)
    {
        var sav = SaveUtil.GetSaveFile(rutaSave)
            ?? throw new InvalidOperationException("no se pudo leer la partida");
        var cantidad = sav.Generation >= 6 ? 995 : 99;
        var puestos = EfectosCartas.DarObjetoPorNombre(sav, [nombreIngles], cantidad);
        InyectorEquipo.GuardarSave(sav, rutaSave);
        return puestos;
    }

    /// <summary>Comprueba los checksums del save usando PKHeX USUM Gen7 Expansion.</summary>
    public static (bool Validos, string Info)? ChecksumsValidos(string rutaSave)
    {
        var sav = SaveUtil.GetSaveFile(rutaSave);
        return sav is null ? null : (sav.ChecksumsValid, sav.ChecksumInfo);
    }

    /// <summary>Devuelve la lista completa de nombres de movimientos en español de USUM Gen7 Expansion.</summary>
    public static IReadOnlyList<string> NombresMovimientosEs() => GameInfo.GetStrings("es").Move;

    /// <summary>Extrae el equipo del .sav para Hall of Fame usando PKHeX USUM Gen7 Expansion.</summary>
    public static string? ExtraerEquipoHofJson(string rutaSave, string lockeId)
        => HallOfFameSyncService.ExtraerEquipoJson(rutaSave, lockeId);

    /// <summary>Procesa la cola completa de acciones usando el PKHeX.Core de USUM Gen7 Expansion.</summary>
    public static async Task<List<(string ActionId, string Estado, string ResultMessage, string? ErrorMessage)>> ProcesarColaAsync(
        string lockeId,
        string playerTag,
        string rutaSave,
        string datosDir,
        string? vendorDir,
        string? romName,
        string? romPath,
        string? detectedGame,
        Func<bool> emuladorAbierto,
        Action<string>? alProgresar,
        Func<string, string, CancellationToken, Task<string>> leerColaJson,
        Func<string, string, string, CancellationToken, Task<(string? AccionJson, string? ETag)>> leerAccionJson,
        Func<string, string, string, string, CancellationToken, Task<bool>> reclamarAccionJson,
        Func<string, string, string, string, string, string?, CancellationToken, Task> marcarResultado,
        Func<string, string, string, string, CancellationToken, Task> devolverAPendiente,
        Func<string, CancellationToken, Task<List<string>>> listarJugadoresLocke,
        Func<string, string, CancellationToken, Task<string?>> leerRosterSnapshotJson,
        Func<string, string, CancellationToken, Task<string?>> leerBloqueosJson,
        Func<string, string, string, CancellationToken, Task> guardarBloqueosJson,
        Func<string, string, string, string, CancellationToken, Task> encolarAccionJson,
        Func<string, List<(int PartyIndex, int Box, int Slot, ushort Species, string Nombre, int Nivel, bool Shiny, bool Debilitado, string Etiqueta, string Tooltip, bool Bloqueado, string? MotivoBloqueo)>, (int PartyIndex, int Box, int Slot)?>? pedirObjetivo,
        Func<string, List<(uint Pid, int PartyIndex, int Box, int Slot, ushort Species, string Nombre, int Nivel, bool Shiny, bool Debilitado, string Etiqueta, bool Bloqueado, string? MotivoBloqueo)>, (int PartyIndex, int Box, int Slot)?>? pedirObjetivoRival,
        Func<string, int?>? pedirNaturaleza,
        Func<string, IReadOnlyList<string>, string?>? pedirRival,
        Func<string, Dictionary<string, int>?>? pedirRepartoEvs,
        Func<string, int, int[], Dictionary<string, int>?>? pedirAdicionEvs,
        Func<string, ushort, ushort?>? pedirMovimiento,
        Func<string, IReadOnlyList<ushort>, int?>? pedirMovimientoReemplazo,
        Func<string, IReadOnlyList<ushort>, ushort?>? pedirMovimientoDeLista,
        Func<string, IReadOnlyList<(int Id, string Nombre)>, int?>? pedirObjetoDeLista,
        Func<string, IReadOnlyList<(int Id, string Nombre)>, int?>? pedirHabilidad,
        Func<string, string?>? pedirStat,
        Func<string, List<string>?>? pedirDosStats,
        Func<string, int?>? pedirNivel,
        Func<string, string?>? pedirMote,
        Func<string, int[], int[], int, (int[] Ivs, int[] Evs)?>? pedirEdicionStats,
        CancellationToken ct = default)
    {
        var firebase = new BridgeColaFirebase(
            alProgresar,
            leerColaJson,
            leerAccionJson,
            reclamarAccionJson,
            marcarResultado,
            devolverAPendiente,
            listarJugadoresLocke,
            leerRosterSnapshotJson,
            leerBloqueosJson,
            guardarBloqueosJson,
            encolarAccionJson);

        var cola = new ColaLauncherService(firebase, datosDir, emuladorAbierto)
        {
            VendorDir = vendorDir,
            AlProgresar = alProgresar,
            PedirObjetivo = pedirObjetivo is null
                ? null
                : (titulo, objetivos) =>
                {
                    var items = objetivos.Select(ConvertirObjetivo).ToList();
                    var elegido = pedirObjetivo(titulo, items);
                    return elegido is null ? null : new UbicacionPkm(elegido.Value.PartyIndex, elegido.Value.Box, elegido.Value.Slot);
                },
            PedirObjetivoRival = pedirObjetivoRival is null
                ? null
                : (titulo, objetivos) =>
                {
                    var items = objetivos.Select(o => (
                        o.Pid, o.Ubicacion.PartyIndex, o.Ubicacion.Box, o.Ubicacion.Slot,
                        o.Species, o.Nombre, o.Nivel, o.Shiny, o.Debilitado, o.Etiqueta, o.Bloqueado, o.MotivoBloqueo)).ToList();
                    var elegido = pedirObjetivoRival(titulo, items);
                    return elegido is null ? null : new UbicacionPkm(elegido.Value.PartyIndex, elegido.Value.Box, elegido.Value.Slot);
                },
            PedirNaturaleza = pedirNaturaleza is null
                ? null
                : titulo =>
                {
                    var nat = pedirNaturaleza(titulo);
                    return nat is >= 0 and < 25 ? (Nature)nat.Value : null;
                },
            PedirRival = pedirRival,
            PedirRepartoEvs = pedirRepartoEvs,
            PedirAdicionEvs = pedirAdicionEvs,
            PedirMovimiento = pedirMovimiento,
            PedirMovimientoReemplazo = pedirMovimientoReemplazo,
            PedirMovimientoDeLista = pedirMovimientoDeLista,
            PedirObjetoDeLista = pedirObjetoDeLista,
            PedirHabilidad = pedirHabilidad,
            PedirStat = pedirStat,
            PedirDosStats = pedirDosStats,
            PedirNivel = pedirNivel,
            PedirMote = pedirMote,
            PedirEdicionStats = pedirEdicionStats is null
                ? null
                : (titulo, pkm, maxEvs) => pedirEdicionStats(
                    titulo,
                    [pkm.IV_HP, pkm.IV_ATK, pkm.IV_DEF, pkm.IV_SPA, pkm.IV_SPD, pkm.IV_SPE],
                    [pkm.EV_HP, pkm.EV_ATK, pkm.EV_DEF, pkm.EV_SPA, pkm.EV_SPD, pkm.EV_SPE],
                    maxEvs),
        };

        var rom = string.IsNullOrWhiteSpace(romPath)
            ? null
            : new RomEntry
            {
                Name = romName ?? "",
                RomPath = romPath,
                DetectedGame = detectedGame ?? "",
                PkhexVariant = PkhexVariants.USUM_GEN7_EXPANSION,
            };

        var res = await cola.ProcesarColaAsync(lockeId, playerTag, rutaSave, rom, ct);
        return res.Select(r => (r.ActionId, r.Estado, r.ResultMessage, r.ErrorMessage)).ToList();
    }

    private static (int PartyIndex, int Box, int Slot, ushort Species, string Nombre, int Nivel, bool Shiny, bool Debilitado, string Etiqueta, string Tooltip, bool Bloqueado, string? MotivoBloqueo)
        ConvertirObjetivo(ObjetivoPkm obj)
    {
        var p = obj.Pkm;
        var s = GameInfo.GetStrings("es");
        var nombreEspecie = p.Species > 0 && p.Species < s.Species.Count ? s.Species[p.Species] : "#" + p.Species;
        var nombre = string.IsNullOrWhiteSpace(p.Nickname) ? nombreEspecie : p.Nickname;
        var tooltip = "";
        if (!obj.OcultarDetalles)
        {
            var hab = p.Format == 4 ? p.Data[0x15] : p.Ability;
            var nombreHab = hab >= 0 && hab < s.Ability.Count ? s.Ability[hab] : "#" + hab;
            var ataques = string.Join(", ", p.Moves.Where(m => m > 0)
                .Select(m => m < s.Move.Count ? s.Move[m] : "#" + m));
            var ivs = $"HP {p.IV_HP} · ATK {p.IV_ATK} · DEF {p.IV_DEF} · SPA {p.IV_SPA} · SPD {p.IV_SPD} · SPE {p.IV_SPE}";
            var evs = $"HP {p.EV_HP} · ATK {p.EV_ATK} · DEF {p.EV_DEF} · SPA {p.EV_SPA} · SPD {p.EV_SPD} · SPE {p.EV_SPE}";
            tooltip = $"{nombreEspecie}  Nv{p.CurrentLevel}  ({p.IV_HP + p.IV_ATK + p.IV_DEF + p.IV_SPA + p.IV_SPD + p.IV_SPE} IVs)\n" +
                      $"IVs:  {ivs}\nEVs:  {evs}\nHabilidad: {nombreHab}\nAtaques: {(ataques.Length == 0 ? "—" : ataques)}";
        }

        return (
            obj.Ubicacion.PartyIndex,
            obj.Ubicacion.Box,
            obj.Ubicacion.Slot,
            p.Species,
            nombre,
            p.CurrentLevel,
            p.IsShiny,
            obj.Ubicacion.EsEquipo && p.Stat_HPCurrent <= 0,
            obj.Etiqueta(),
            tooltip,
            obj.Bloqueado,
            obj.MotivoBloqueo);
    }

    private sealed class BridgeColaFirebase : IColaFirebase
    {
        private readonly Func<string, string, CancellationToken, Task<string>> _leerColaJson;
        private readonly Func<string, string, string, CancellationToken, Task<(string? AccionJson, string? ETag)>> _leerAccionJson;
        private readonly Func<string, string, string, string, CancellationToken, Task<bool>> _reclamarAccionJson;
        private readonly Func<string, string, string, string, string, string?, CancellationToken, Task> _marcarResultado;
        private readonly Func<string, string, string, string, CancellationToken, Task> _devolverAPendiente;
        private readonly Func<string, CancellationToken, Task<List<string>>> _listarJugadoresLocke;
        private readonly Func<string, string, CancellationToken, Task<string?>> _leerRosterSnapshotJson;
        private readonly Func<string, string, CancellationToken, Task<string?>> _leerBloqueosJson;
        private readonly Func<string, string, string, CancellationToken, Task> _guardarBloqueosJson;
        private readonly Func<string, string, string, string, CancellationToken, Task> _encolarAccionJson;

        public Action<string>? Registro { get; set; }

        public BridgeColaFirebase(
            Action<string>? registro,
            Func<string, string, CancellationToken, Task<string>> leerColaJson,
            Func<string, string, string, CancellationToken, Task<(string? AccionJson, string? ETag)>> leerAccionJson,
            Func<string, string, string, string, CancellationToken, Task<bool>> reclamarAccionJson,
            Func<string, string, string, string, string, string?, CancellationToken, Task> marcarResultado,
            Func<string, string, string, string, CancellationToken, Task> devolverAPendiente,
            Func<string, CancellationToken, Task<List<string>>> listarJugadoresLocke,
            Func<string, string, CancellationToken, Task<string?>> leerRosterSnapshotJson,
            Func<string, string, CancellationToken, Task<string?>> leerBloqueosJson,
            Func<string, string, string, CancellationToken, Task> guardarBloqueosJson,
            Func<string, string, string, string, CancellationToken, Task> encolarAccionJson)
        {
            Registro = registro;
            _leerColaJson = leerColaJson;
            _leerAccionJson = leerAccionJson;
            _reclamarAccionJson = reclamarAccionJson;
            _marcarResultado = marcarResultado;
            _devolverAPendiente = devolverAPendiente;
            _listarJugadoresLocke = listarJugadoresLocke;
            _leerRosterSnapshotJson = leerRosterSnapshotJson;
            _leerBloqueosJson = leerBloqueosJson;
            _guardarBloqueosJson = guardarBloqueosJson;
            _encolarAccionJson = encolarAccionJson;
        }

        public async Task<Dictionary<string, AccionLauncher>> LeerColaAsync(string lockeId, string playerTag, CancellationToken ct = default)
        {
            var json = await _leerColaJson(lockeId, playerTag, ct);
            return JsonSerializer.Deserialize<Dictionary<string, AccionLauncher>>(json, JsonOpts) ?? new();
        }

        public async Task<(AccionLauncher? Accion, string? ETag)> LeerAccionAsync(string lockeId, string playerTag, string actionId, CancellationToken ct = default)
        {
            var (json, etag) = await _leerAccionJson(lockeId, playerTag, actionId, ct);
            var acc = string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<AccionLauncher>(json, JsonOpts);
            return (acc, etag);
        }

        public Task<bool> ReclamarAccionAsync(string lockeId, string playerTag, string actionId, AccionLauncher accion, CancellationToken ct = default)
        {
            var json = JsonSerializer.Serialize(accion, JsonOpts);
            return _reclamarAccionJson(lockeId, playerTag, actionId, json, ct);
        }

        public Task MarcarResultadoAsync(string lockeId, string playerTag, string actionId, string status, string resultMessage, string? errorMessage = null, CancellationToken ct = default)
            => _marcarResultado(lockeId, playerTag, actionId, status, resultMessage, errorMessage, ct);

        public Task DevolverAPendienteAsync(string lockeId, string playerTag, string actionId, string motivo, CancellationToken ct = default)
            => _devolverAPendiente(lockeId, playerTag, actionId, motivo, ct);

        public Task<List<string>> ListarJugadoresLockeAsync(string lockeId, CancellationToken ct = default)
            => _listarJugadoresLocke(lockeId, ct);

        public async Task<RosterSnapshot?> LeerRosterSnapshotAsync(string lockeId, string playerTag, CancellationToken ct = default)
        {
            var json = await _leerRosterSnapshotJson(lockeId, playerTag, ct);
            return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<RosterSnapshot>(json, JsonOpts);
        }

        public async Task<PokemonLocks?> LeerBloqueosAsync(string lockeId, string playerTag, CancellationToken ct = default)
        {
            var json = await _leerBloqueosJson(lockeId, playerTag, ct);
            return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<PokemonLocks>(json, JsonOpts);
        }

        public Task GuardarBloqueosAsync(string lockeId, string playerTag, PokemonLocks bloqueos, CancellationToken ct = default)
            => _guardarBloqueosJson(lockeId, playerTag, JsonSerializer.Serialize(bloqueos, JsonOpts), ct);

        public Task EncolarAccionAsync(string lockeId, string targetPlayerTag, string actionId, AccionLauncher accion, CancellationToken ct = default)
            => _encolarAccionJson(lockeId, targetPlayerTag, actionId, JsonSerializer.Serialize(accion, JsonOpts), ct);
    }
}
