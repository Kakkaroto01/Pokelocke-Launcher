using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PokeLobby.PokeLocke;
using PokeLobby.Watcher;

namespace PokeLobby.LauncherUi;

/// <summary>
/// Carga y ejecuta el motor <c>PokeLobby.UsumExpansion.dll</c> en un <see cref="AssemblyLoadContext"/>
/// aislado usando el <c>PKHeX.Core.dll</c> de Aqua-0 (<c>vendor\PKHeX-Variantes\USUM-Gen7Expansion</c>),
/// evitando conflictos de identidad con el PKHeX.Core oficial del proceso principal.
/// </summary>
internal static class UsumExpansionHost
{
    private static readonly object Lock = new();
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static string? _vendorCargado;
    private static Type? _engineType;

    private static string RutaMotor => Path.Combine(AppContext.BaseDirectory, "variantes", "PokeLobby.UsumExpansion.dll");

    private static string? RutaPkhexVariante(string? vendorDir)
    {
        if (string.IsNullOrWhiteSpace(vendorDir)) return null;
        var ruta = Path.Combine(vendorDir, "PKHeX-Variantes", PkhexVariants.USUM_GEN7_EXPANSION, "PKHeX.Core.dll");
        return File.Exists(ruta) ? ruta : null;
    }

    public static bool Disponible(string? vendorDir)
        => File.Exists(RutaMotor) && RutaPkhexVariante(vendorDir) is not null;

    private static Type AsegurarMotor(string vendorDir)
    {
        var pkhexPath = RutaPkhexVariante(vendorDir)
            ?? throw new FileNotFoundException($"No se encontró PKHeX.Core.dll de {PkhexVariants.USUM_GEN7_EXPANSION} en {vendorDir}");
        var motorPath = RutaMotor;
        if (!File.Exists(motorPath))
            throw new FileNotFoundException($"No se encontró el motor {motorPath}");

        lock (Lock)
        {
            if (_engineType is not null && string.Equals(_vendorCargado, pkhexPath, StringComparison.OrdinalIgnoreCase))
                return _engineType;

            var ctx = new UsumExpansionLoadContext(motorPath, pkhexPath);
            var asm = ctx.LoadFromAssemblyPath(motorPath);
            _engineType = asm.GetType("PokeLobby.UsumExpansion.UsumExpansionEngine", throwOnError: true)!;
            _vendorCargado = pkhexPath;
            return _engineType;
        }
    }

    public static IReadOnlyList<string> NombresMovimientosEs(string vendorDir)
    {
        var engine = AsegurarMotor(vendorDir);
        var m = engine.GetMethod("NombresMovimientosEs", BindingFlags.Public | BindingFlags.Static)!;
        return (IReadOnlyList<string>)m.Invoke(null, null)!;
    }

    public static (Dictionary<string, object?> Equipo, int PartyCount)? ConstruirEquipo(string vendorDir, string rutaSave)
    {
        var engine = AsegurarMotor(vendorDir);
        var m = engine.GetMethod("ConstruirEquipo", BindingFlags.Public | BindingFlags.Static)!;
        return ((Dictionary<string, object?>, int)?)m.Invoke(null, [rutaSave]);
    }

    public static RosterSnapshot? ConstruirRosterSnapshot(string vendorDir, string rutaSave, string gameName)
    {
        var engine = AsegurarMotor(vendorDir);
        var m = engine.GetMethod("ConstruirRosterSnapshotJson", BindingFlags.Public | BindingFlags.Static)!;
        var json = (string?)m.Invoke(null, [rutaSave, gameName]);
        return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<RosterSnapshot>(json, JsonOpts);
    }

    public static (TrackerRun Run, TrackerDiff Diff)? SincronizarTracker(string vendorDir, string rutaSave, TrackerRun run)
    {
        var engine = AsegurarMotor(vendorDir);
        var m = engine.GetMethod("SincronizarTrackerJson", BindingFlags.Public | BindingFlags.Static)!;
        var runJson = JsonSerializer.Serialize(run, JsonOpts);
        var res = ((string RunJson, string DiffJson)?)m.Invoke(null, [rutaSave, runJson]);
        if (res is null) return null;
        var actualizado = JsonSerializer.Deserialize<TrackerRun>(res.Value.RunJson, JsonOpts) ?? run;
        var diff = JsonSerializer.Deserialize<TrackerDiff>(res.Value.DiffJson, JsonOpts) ?? new TrackerDiff();
        return (actualizado, diff);
    }

    public static string? ExtraerEquipoHofJson(string vendorDir, string rutaSave, string lockeId)
    {
        var engine = AsegurarMotor(vendorDir);
        var m = engine.GetMethod("ExtraerEquipoHofJson", BindingFlags.Public | BindingFlags.Static)!;
        return (string?)m.Invoke(null, [rutaSave, lockeId]);
    }

    public static int DarObjetoBiblioteca(string vendorDir, string rutaSave, string nombreIngles)
    {
        var engine = AsegurarMotor(vendorDir);
        var m = engine.GetMethod("DarObjetoBiblioteca", BindingFlags.Public | BindingFlags.Static)!;
        return (int)m.Invoke(null, [rutaSave, nombreIngles])!;
    }

    public static (bool Validos, string Info)? ChecksumsValidos(string vendorDir, string rutaSave)
    {
        var engine = AsegurarMotor(vendorDir);
        var m = engine.GetMethod("ChecksumsValidos", BindingFlags.Public | BindingFlags.Static)!;
        return ((bool, string)?)m.Invoke(null, [rutaSave]);
    }

    public static async Task<List<ResultadoAccion>> ProcesarColaAsync(
        string vendorDir,
        FirebaseRtdbClient firebase,
        string lockeId,
        string playerTag,
        string rutaSave,
        string datosDir,
        RomEntry rom,
        Func<bool> emuladorAbierto,
        Action<string>? alProgresar,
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
        var engine = AsegurarMotor(vendorDir);
        var m = engine.GetMethod("ProcesarColaAsync", BindingFlags.Public | BindingFlags.Static)!;

        Func<string, string, CancellationToken, Task<string>> leerColaJson = async (lId, pTag, token) =>
        {
            var cola = await firebase.LeerColaAsync(lId, pTag, token);
            return JsonSerializer.Serialize(cola, JsonOpts);
        };

        Func<string, string, string, CancellationToken, Task<(string?, string?)>> leerAccionJson = async (lId, pTag, actId, token) =>
        {
            var (acc, etag) = await firebase.LeerAccionAsync(lId, pTag, actId, token);
            return (acc is null ? null : JsonSerializer.Serialize(acc, JsonOpts), etag);
        };

        Func<string, string, string, string, CancellationToken, Task<bool>> reclamarAccionJson = (lId, pTag, actId, accJson, token) =>
        {
            var acc = JsonSerializer.Deserialize<AccionLauncher>(accJson, JsonOpts) ?? new AccionLauncher();
            return firebase.ReclamarAccionAsync(lId, pTag, actId, acc, token);
        };

        Func<string, string, string, string, string, string?, CancellationToken, Task> marcarResultado =
            (lId, pTag, actId, status, resultMsg, errMsg, token) =>
                firebase.MarcarResultadoAsync(lId, pTag, actId, status, resultMsg, errMsg, token);

        Func<string, string, string, string, CancellationToken, Task> devolverAPendiente =
            (lId, pTag, actId, motivo, token) =>
                firebase.DevolverAPendienteAsync(lId, pTag, actId, motivo, token);

        Func<string, CancellationToken, Task<List<string>>> listarJugadoresLocke =
            (lId, token) => firebase.ListarJugadoresLockeAsync(lId, token);

        Func<string, string, CancellationToken, Task<string?>> leerRosterSnapshotJson = async (lId, pTag, token) =>
        {
            var snap = await firebase.LeerRosterSnapshotAsync(lId, pTag, token);
            return snap is null ? null : JsonSerializer.Serialize(snap, JsonOpts);
        };

        Func<string, string, CancellationToken, Task<string?>> leerBloqueosJson = async (lId, pTag, token) =>
        {
            var locks = await firebase.LeerBloqueosAsync(lId, pTag, token);
            return locks is null ? null : JsonSerializer.Serialize(locks, JsonOpts);
        };

        Func<string, string, string, CancellationToken, Task> guardarBloqueosJson = (lId, pTag, json, token) =>
        {
            var locks = JsonSerializer.Deserialize<PokemonLocks>(json, JsonOpts) ?? new PokemonLocks();
            return firebase.GuardarBloqueosAsync(lId, pTag, locks, token);
        };

        Func<string, string, string, string, CancellationToken, Task> encolarAccionJson = (lId, targetTag, actId, accJson, token) =>
        {
            var acc = JsonSerializer.Deserialize<AccionLauncher>(accJson, JsonOpts) ?? new AccionLauncher();
            return firebase.EncolarAccionAsync(lId, targetTag, actId, acc, token);
        };

        var task = (Task<List<(string ActionId, string Estado, string ResultMessage, string? ErrorMessage)>>)m.Invoke(null,
        [
            lockeId,
            playerTag,
            rutaSave,
            datosDir,
            vendorDir,
            rom.Name,
            rom.RomPath,
            rom.DetectedGame,
            emuladorAbierto,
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
            encolarAccionJson,
            pedirObjetivo,
            pedirObjetivoRival,
            pedirNaturaleza,
            pedirRival,
            pedirRepartoEvs,
            pedirAdicionEvs,
            pedirMovimiento,
            pedirMovimientoReemplazo,
            pedirMovimientoDeLista,
            pedirObjetoDeLista,
            pedirHabilidad,
            pedirStat,
            pedirDosStats,
            pedirNivel,
            pedirMote,
            pedirEdicionStats,
            ct,
        ])!;

        var resultados = await task;
        return resultados.Select(r => new ResultadoAccion(r.ActionId, r.Estado, r.ResultMessage, r.ErrorMessage)).ToList();
    }

    private sealed class UsumExpansionLoadContext : AssemblyLoadContext
    {
        private readonly string _motorDir;
        private readonly string _pkhexPath;

        public UsumExpansionLoadContext(string motorPath, string pkhexPath) : base(isCollectible: false)
        {
            _motorDir = Path.GetDirectoryName(motorPath)!;
            _pkhexPath = pkhexPath;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (string.Equals(assemblyName.Name, "PKHeX.Core", StringComparison.OrdinalIgnoreCase))
                return LoadFromAssemblyPath(_pkhexPath);

            var local = Path.Combine(_motorDir, assemblyName.Name + ".dll");
            if (File.Exists(local))
                return LoadFromAssemblyPath(local);

            return null;
        }
    }
}
