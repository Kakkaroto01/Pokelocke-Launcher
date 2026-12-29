using System.Linq;
using PKHeX.Core;
using PokeLobby.PokeLocke;
using Xunit;

namespace PokeLobby.Tests;

public sealed class TrackerTests
{
    [Fact]
    public void LineaBase_ImportaExistentesSinDispararFalsasAlertas()
    {
        var sav = BlankSaveFile.Get(GameVersion.B, "TEST", LanguageID.Spanish);
        Ayuda.RellenarEquipo(sav, 25, 6);
        var p0 = sav.GetPartySlotAtIndex(0);
        p0.PID = 0x10000001;
        p0.MetLocation = 5;
        p0.Stat_HPCurrent = 100;
        p0.RefreshChecksum();
        sav.SetPartySlotAtIndex(p0, 0);

        var p1 = sav.GetPartySlotAtIndex(1);
        p1.PID = 0x10000002;
        p1.MetLocation = 10;
        p1.Stat_HPCurrent = 100;
        p1.RefreshChecksum();
        sav.SetPartySlotAtIndex(p1, 1);

        var run = new TrackerRun { RomPath = "C:\\roms\\negro.nds" };
        var diff = NuzlockeTrackerService.SincronizarConSave(run, sav);

        Assert.True(diff.EsLineaBase);
        Assert.Equal(0, diff.NuevasCapturas);
        Assert.Equal(0, diff.NuevasMuertes);
        Assert.True(run.Inicializado);
        Assert.Equal(2, run.Entradas.Count);
        Assert.Equal(2, run.Resumen().Vivos);
    }

    [Fact]
    public void DetectaCaptura_Evolucion_Muerte0HP_CajaCementerio_YDeshacer()
    {
        var sav = BlankSaveFile.Get(GameVersion.B, "TEST", LanguageID.Spanish);
        Ayuda.RellenarEquipo(sav, 25);
        var p0 = sav.GetPartySlotAtIndex(0);
        p0.PID = 0x20000001;
        p0.MetLocation = 7;
        p0.Stat_HPCurrent = 80;
        p0.RefreshChecksum();
        sav.SetPartySlotAtIndex(p0, 0);

        var run = new TrackerRun { RomPath = "C:\\roms\\negro.nds" };
        NuzlockeTrackerService.SincronizarConSave(run, sav);

        // 1) Evolución de Pikachu (#25 -> Raichu #26) + nueva captura en equipo (Charmander #4)
        p0.Species = 26;
        p0.RefreshChecksum();
        sav.SetPartySlotAtIndex(p0, 0);

        var nuevo = sav.BlankPKM;
        nuevo.Species = 4;
        nuevo.PID = 0x20000002;
        nuevo.CurrentLevel = 12;
        nuevo.Stat_Level = 12;
        nuevo.Stat_HPCurrent = 35;
        nuevo.MetLocation = 12;
        nuevo.RefreshChecksum();
        sav.SetPartySlotAtIndex(nuevo, 1);

        var diff1 = NuzlockeTrackerService.SincronizarConSave(run, sav);
        Assert.False(diff1.EsLineaBase);
        Assert.Equal(1, diff1.NuevasCapturas);
        Assert.Equal(1, diff1.NuevasEvoluciones);
        Assert.Equal(0, diff1.NuevasMuertes);
        Assert.Equal(1, run.Resumen().Evoluciones);

        // 2) Charmander cae a 0 HP al guardar → baja automática
        nuevo.Stat_HPCurrent = 0;
        nuevo.RefreshChecksum();
        sav.SetPartySlotAtIndex(nuevo, 1);

        var diff2 = NuzlockeTrackerService.SincronizarConSave(run, sav);
        Assert.Equal(1, diff2.NuevasMuertes);
        Assert.Equal(1, run.Resumen().Muertes);
        Assert.Equal(1, run.Resumen().Vivos);

        // 3) Deshacer baja vuelve a ponerlo vivo y no se re-marca al sincronizar mientras siga a 0 HP
        Assert.True(NuzlockeTrackerService.DeshacerMuerte(run, 0x20000002));
        Assert.Equal(0, run.Resumen().Muertes);
        Assert.Equal(2, run.Resumen().Vivos);

        var diffDeshecha = NuzlockeTrackerService.SincronizarConSave(run, sav);
        Assert.Equal(0, diffDeshecha.NuevasMuertes);
        Assert.Equal(0, run.Resumen().Muertes);
        Assert.Equal(2, run.Resumen().Vivos);

        // Si se cura (HP > 0) y luego vuelve a caer a 0 HP, vuelve a detectarlo
        nuevo.Stat_HPCurrent = 35;
        nuevo.RefreshChecksum();
        sav.SetPartySlotAtIndex(nuevo, 1);
        NuzlockeTrackerService.SincronizarConSave(run, sav);

        nuevo.Stat_HPCurrent = 0;
        nuevo.RefreshChecksum();
        sav.SetPartySlotAtIndex(nuevo, 1);
        var diffReCaido = NuzlockeTrackerService.SincronizarConSave(run, sav);
        Assert.Equal(1, diffReCaido.NuevasMuertes);
        Assert.True(NuzlockeTrackerService.DeshacerMuerte(run, 0x20000002));

        // 4) Mover Raichu a la última caja (cementerio por defecto) → baja automática
        var ultimaCaja = sav.BoxCount - 1;
        sav.SetBoxSlotAtIndex(p0, ultimaCaja, 0);
        sav.SetPartySlotAtIndex(nuevo, 0);
        sav.SetPartySlotAtIndex(sav.BlankPKM, 1);
        nuevo.Stat_HPCurrent = 35;
        sav.SetPartySlotAtIndex(nuevo, 0);

        var diff3 = NuzlockeTrackerService.SincronizarConSave(run, sav);
        Assert.Equal(1, diff3.NuevasMuertes);
        Assert.Equal(TrackerEstado.Muerto, run.Entradas.First(e => e.Pid == 0x20000001).Estado);

        // 5) Ruta fallada manual y persistencia en TrackerStore
        NuzlockeTrackerService.RegistrarRutaFallada(run, "Ruta 3");
        Assert.Equal(1, run.Resumen().RutasFalladas);

        var dir = Ayuda.DirDatosTemporal();
        TrackerStore.Guardar(dir, run);
        var recargado = TrackerStore.Cargar(dir, run.RomPath);
        Assert.Equal(run.Entradas.Count, recargado.Entradas.Count);
        Assert.Equal(1, recargado.Resumen().Muertes);
        Assert.Equal(1, recargado.Resumen().RutasFalladas);
    }

    [Fact]
    public void PidCero_NoDuplicaEnResincronizacion_Y_NinjaskShedinjaNoSePisan()
    {
        var sav = BlankSaveFile.Get(GameVersion.B, "TEST", LanguageID.Spanish);

        // Regalo/estático con PID == 0
        var p0 = sav.BlankPKM;
        p0.Species = 133;
        p0.PID = 0;
        p0.MetLocation = 5;
        p0.CurrentLevel = 15;
        p0.Stat_Level = 15;
        p0.Stat_HPCurrent = 40;
        p0.IV_HP = 12;
        p0.RefreshChecksum();
        sav.SetPartySlotAtIndex(p0, 0);

        // Ninjask (#291) y Shedinja (#292) compartiendo PID 0xBEEF0001
        var ninjask = sav.BlankPKM;
        ninjask.Species = 291;
        ninjask.PID = 0xBEEF0001;
        ninjask.MetLocation = 8;
        ninjask.CurrentLevel = 20;
        ninjask.Stat_Level = 20;
        ninjask.Stat_HPCurrent = 55;
        ninjask.RefreshChecksum();
        sav.SetPartySlotAtIndex(ninjask, 1);

        var shedinja = sav.BlankPKM;
        shedinja.Species = 292;
        shedinja.PID = 0xBEEF0001;
        shedinja.MetLocation = 8;
        shedinja.CurrentLevel = 20;
        shedinja.Stat_Level = 20;
        shedinja.Stat_HPCurrent = 1;
        shedinja.RefreshChecksum();
        sav.SetPartySlotAtIndex(shedinja, 2);

        var run = new TrackerRun { RomPath = "C:\\roms\\negro.nds" };
        var d1 = NuzlockeTrackerService.SincronizarConSave(run, sav);
        Assert.True(d1.EsLineaBase);
        Assert.Equal(3, run.Entradas.Count);

        // Resincronizar sin cambios: no debe duplicar PID == 0 ni falsear evoluciones entre Ninjask y Shedinja
        var d2 = NuzlockeTrackerService.SincronizarConSave(run, sav);
        Assert.Equal(0, d2.NuevasCapturas);
        Assert.Equal(0, d2.NuevasEvoluciones);
        Assert.Equal(3, run.Entradas.Count);
        Assert.Equal(0, run.Resumen().Evoluciones);
    }
}
