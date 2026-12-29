using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PKHeX.Core;
using PokeLobby.PokeLocke;
using Xunit;

namespace PokeLobby.Tests;

/// <summary>
/// Pruebas de extremo a extremo (2 jugadores) para las 6 cartas de interacción rival / protección:
/// Neutralizador (43), Robo Pokémon (85), Gas neutralizador (87), Veneno neutralizador (88),
/// Rechazo (91) y Escudo (92).
/// </summary>
public sealed class CartasRivalesTests
{
    private const string LockeId = "locke-pvp";
    private const string Atacante = "David_1111";
    private const string Rival = "Freme_2222";

    [Fact]
    public async Task Neutralizador_43_PoneTodosIvsACeroYCambiaNaturalezaEnRival()
    {
        var rutaAtacante = Ayuda.SaveEnBlancoExportable(GameVersion.B, 25, 6);
        var rutaRival = Ayuda.SaveEnBlancoExportable(GameVersion.B, 149, 94);
        var savRival = SaveUtil.GetSaveFile(rutaRival)!;
        var objetivoRival = savRival.GetPartySlotAtIndex(0);
        objetivoRival.PID = 0x12345678;
        objetivoRival.Nature = Nature.Adamant;
        objetivoRival.RefreshChecksum();
        savRival.SetPartySlotAtIndex(objetivoRival, 0);
        Ayuda.EscribirFixture(savRival, rutaRival);

        var fb = new FakeFirebase();
        fb.Jugadores.AddRange([Atacante, Rival]);
        fb.Snapshots[Rival] = RosterSnapshot.Construir(savRival, "Negro");
        fb.AgregarPara(Atacante, "act-43", Ayuda.Accion(AccionTipo.CardEffect, a =>
        {
            a.CardId = EfectosCartas.Neutralizador;
            a.CardName = "Neutralizador";
            a.CreatedBy = Atacante;
        }, "Negro"));

        // 1) Turno del atacante: elige el Pokémon del rival y naturaleza Modest
        var srvAtacante = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        srvAtacante.PedirObjetivoRival = (_, lista) => lista[0].Ubicacion;
        srvAtacante.PedirNaturaleza = _ => Nature.Modest;
        var resAtacante = await srvAtacante.ProcesarColaAsync(LockeId, Atacante, rutaAtacante);
        Assert.True(resAtacante.Single().Estado == AccionEstado.Aplicada, $"{resAtacante.Single().ResultMessage} | {resAtacante.Single().ErrorMessage}");

        // Verificar que se encoló acción obligatoria en la cola del rival
        var accionEnRival = fb.ColasPorJugador[Rival].Values.Single();
        Assert.True(accionEnRival.EsEfectoRivalObligatorio());
        Assert.Equal(EfectosCartas.Neutralizador, accionEnRival.CardId);

        // 2) Turno del rival: se aplica automáticamente sin preguntar
        var srvRival = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        var resRival = await srvRival.ProcesarColaAsync(LockeId, Rival, rutaRival);
        Assert.Equal(AccionEstado.Aplicada, resRival.Single().Estado);

        var leido = SaveUtil.GetSaveFile(rutaRival)!.GetPartySlotAtIndex(0);
        Assert.Equal(0, leido.IV_HP);
        Assert.Equal(0, leido.IV_ATK);
        Assert.Equal(0, leido.IV_DEF);
        Assert.Equal(0, leido.IV_SPA);
        Assert.Equal(0, leido.IV_SPD);
        Assert.Equal(0, leido.IV_SPE);
        Assert.Equal(Nature.Modest, leido.Nature);
    }

    [Fact]
    public async Task Escudo_92_ProtegePermanentementePorPidContraCartasRivales()
    {
        var rutaAtacante = Ayuda.SaveEnBlancoExportable(GameVersion.B, 25, 6);
        var rutaRival = Ayuda.SaveEnBlancoExportable(GameVersion.B, 149, 94);
        var savRival = SaveUtil.GetSaveFile(rutaRival)!;
        var p0 = savRival.GetPartySlotAtIndex(0);
        p0.PID = 0xAABBCCDD;
        p0.RefreshChecksum();
        savRival.SetPartySlotAtIndex(p0, 0);
        var p1 = savRival.GetPartySlotAtIndex(1);
        p1.PID = 0x11223344;
        p1.RefreshChecksum();
        savRival.SetPartySlotAtIndex(p1, 1);
        Ayuda.EscribirFixture(savRival, rutaRival);

        var fb = new FakeFirebase();
        fb.Jugadores.AddRange([Atacante, Rival]);
        fb.Snapshots[Rival] = RosterSnapshot.Construir(savRival, "Negro");
        fb.AgregarPara(Rival, "escudo-1", Ayuda.Accion(AccionTipo.CardEffect, a =>
        {
            a.CardId = EfectosCartas.Escudo;
            a.CardName = "Escudo";
            a.CreatedBy = Rival;
        }, "Negro"));

        // 1) Rival activa Escudo en su slot 0 (PID 0xAABBCCDD)
        var srvRival = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        var resEscudo = await srvRival.ProcesarColaAsync(LockeId, Rival, rutaRival);
        Assert.True(resEscudo.Single().Estado == AccionEstado.Aplicada, $"{resEscudo.Single().ResultMessage} | {resEscudo.Single().ErrorMessage}");
        Assert.True(fb.Bloqueos[Rival].TieneEscudo(0xAABBCCDD));

        // 2) Atacante intenta usar Gas neutralizador (87): el slot 0 aparece bloqueado por Escudo
        fb.AgregarPara(Atacante, "gas-1", Ayuda.Accion(AccionTipo.CardEffect, a =>
        {
            a.CardId = EfectosCartas.GasNeutralizador;
            a.CardName = "Gas neutralizador";
            a.CreatedBy = Atacante;
        }, "Negro"));

        List<ObjetivoRemoto>? vistosPorAtacante = null;
        var srvAtacante = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        srvAtacante.PedirObjetivoRival = (_, lista) =>
        {
            vistosPorAtacante = lista;
            return lista.First(o => !o.Bloqueado).Ubicacion; // elige el slot 1 (sin escudo)
        };
        var resAtacante = await srvAtacante.ProcesarColaAsync(LockeId, Atacante, rutaAtacante);
        Assert.True(resAtacante.Single().Estado == AccionEstado.Aplicada, $"{resAtacante.Single().ResultMessage} | {resAtacante.Single().ErrorMessage}");
        Assert.NotNull(vistosPorAtacante);
        Assert.True(vistosPorAtacante![0].Bloqueado);
        Assert.Contains("Escudo", vistosPorAtacante[0].MotivoBloqueo!);
        Assert.False(vistosPorAtacante[1].Bloqueado);
    }

    [Fact]
    public async Task Rechazo_91_BloqueaMejorasAlPropietarioPeroPermiteSabotajeRival()
    {
        var rutaAtacante = Ayuda.SaveEnBlancoExportable(GameVersion.B, 25, 6);
        var rutaRival = Ayuda.SaveEnBlancoExportable(GameVersion.B, 149, 94);
        var savRival = SaveUtil.GetSaveFile(rutaRival)!;
        var p0 = savRival.GetPartySlotAtIndex(0);
        p0.PID = 0x55667788;
        p0.RefreshChecksum();
        savRival.SetPartySlotAtIndex(p0, 0);
        Ayuda.EscribirFixture(savRival, rutaRival);

        var fb = new FakeFirebase();
        fb.Jugadores.AddRange([Atacante, Rival]);
        fb.Snapshots[Rival] = RosterSnapshot.Construir(savRival, "Negro");
        fb.AgregarPara(Atacante, "rechazo-1", Ayuda.Accion(AccionTipo.CardEffect, a =>
        {
            a.CardId = EfectosCartas.Rechazo;
            a.CardName = "Rechazo";
            a.CreatedBy = Atacante;
        }, "Negro"));

        // 1) Atacante envía Rechazo al slot 0 del rival
        var srvAtacante = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        srvAtacante.PedirObjetivoRival = (_, lista) => lista[0].Ubicacion;
        await srvAtacante.ProcesarColaAsync(LockeId, Atacante, rutaAtacante);

        // 2) Rival recibe Rechazo obligatoriamente
        var dirDatosRival = Ayuda.DirDatosTemporal();
        var srvRival = Ayuda.Servicio(fb, dirDatosRival, fixtures: true);
        var resRival = await srvRival.ProcesarColaAsync(LockeId, Rival, rutaRival);
        Assert.Equal(AccionEstado.Aplicada, resRival.Single().Estado);
        Assert.True(fb.Bloqueos[Rival].TieneRechazo(0x55667788));

        // 3) Rival intenta usar una carta de mejora (Entreno diario 41): el slot 0 aparece bloqueado
        fb.AgregarPara(Rival, "mejora-1", Ayuda.Accion(AccionTipo.CardEffect, a =>
        {
            a.CardId = 41;
            a.CardName = "Entreno diario";
            a.CreatedBy = Rival;
        }, "Negro"));
        List<ObjetivoPkm>? vistosPorRival = null;
        srvRival.PedirObjetivo = (_, lista) =>
        {
            vistosPorRival = lista;
            return null;
        };
        await srvRival.ProcesarColaAsync(LockeId, Rival, rutaRival);
        Assert.NotNull(vistosPorRival);
        Assert.True(vistosPorRival![0].Bloqueado);
        Assert.Contains("Rechazo", vistosPorRival[0].MotivoBloqueo!);

        // 4) El atacante SIGUE pudiendo seleccionar ese Pokémon rechazado para usar Neutralizador
        fb.AgregarPara(Atacante, "neut-2", Ayuda.Accion(AccionTipo.CardEffect, a =>
        {
            a.CardId = EfectosCartas.Neutralizador;
            a.CardName = "Neutralizador";
            a.CreatedBy = Atacante;
        }, "Negro"));
        List<ObjetivoRemoto>? vistosPorAtacante = null;
        srvAtacante.PedirObjetivoRival = (_, lista) => { vistosPorAtacante = lista; return lista[0].Ubicacion; };
        srvAtacante.PedirNaturaleza = _ => Nature.Lax;
        var resNeut = await srvAtacante.ProcesarColaAsync(LockeId, Atacante, rutaAtacante);
        Assert.Equal(AccionEstado.Aplicada, resNeut.Single().Estado);
        Assert.False(vistosPorAtacante![0].Bloqueado);
    }

    [Fact]
    public async Task RoboPokemon_85_QuitaPokemonAlRivalYLoEntregaIntegroAlLadron()
    {
        var rutaAtacante = Ayuda.SaveEnBlancoExportable(GameVersion.B, 25);
        var rutaRival = Ayuda.SaveEnBlancoExportable(GameVersion.B, 149, 94);
        var savRival = SaveUtil.GetSaveFile(rutaRival)!;
        var victima = savRival.GetPartySlotAtIndex(1); // Gengar (#94)
        victima.PID = 0xDEADBEEF;
        victima.IV_SPA = 31;
        victima.IV_SPE = 31;
        victima.Nickname = "Sombra";
        victima.IsNicknamed = true;
        victima.RefreshChecksum();
        savRival.SetPartySlotAtIndex(victima, 1);
        Ayuda.EscribirFixture(savRival, rutaRival);

        var fb = new FakeFirebase();
        fb.Jugadores.AddRange([Atacante, Rival]);
        fb.Snapshots[Rival] = RosterSnapshot.Construir(savRival, "Negro");
        fb.AgregarPara(Atacante, "robo-1", Ayuda.Accion(AccionTipo.CardEffect, a =>
        {
            a.CardId = EfectosCartas.RoboPokemon;
            a.CardName = "Robo Pokémon";
            a.CreatedBy = Atacante;
        }, "Negro"));

        // 1) Atacante elige a Gengar (#94) del rival
        var srvAtacante = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        srvAtacante.PedirObjetivoRival = (_, lista) => lista[1].Ubicacion;
        var res1 = await srvAtacante.ProcesarColaAsync(LockeId, Atacante, rutaAtacante);
        Assert.Equal(AccionEstado.Aplicada, res1.Single().Estado);

        // 2) Rival abre el juego: se le quita Gengar y se encola la entrega al atacante
        var srvRival = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        var res2 = await srvRival.ProcesarColaAsync(LockeId, Rival, rutaRival);
        Assert.Equal(AccionEstado.Aplicada, res2.Single().Estado);

        var savRivalDespues = SaveUtil.GetSaveFile(rutaRival)!;
        Assert.Equal(1, savRivalDespues.PartyCount);
        Assert.Equal(149, savRivalDespues.GetPartySlotAtIndex(0).Species);

        // 3) Atacante procesa la entrega y recibe al Gengar íntegro
        var res3 = await srvAtacante.ProcesarColaAsync(LockeId, Atacante, rutaAtacante);
        Assert.True(res3.Single().Estado == AccionEstado.Aplicada, $"{res3.Single().ResultMessage} | {res3.Single().ErrorMessage}");

        var savAtacanteDespues = SaveUtil.GetSaveFile(rutaAtacante)!;
        Assert.Equal(2, savAtacanteDespues.PartyCount);
        var robado = savAtacanteDespues.GetPartySlotAtIndex(1);
        Assert.Equal(94, robado.Species);
        Assert.Equal(0xDEADBEEF, robado.PID);
        Assert.Equal(31, robado.IV_SPA);
        Assert.Equal(31, robado.IV_SPE);
        Assert.Equal("Sombra", robado.Nickname);
    }

    [Fact]
    public async Task DualockeEdicionesHermanas_NegroEnviaCartaABlanco_SinFalloDeJuego()
    {
        var rutaAtacante = Ayuda.SaveEnBlancoExportable(GameVersion.B, 25);
        var rutaRival = Ayuda.SaveEnBlancoExportable(GameVersion.W, 149);
        var savRival = SaveUtil.GetSaveFile(rutaRival)!;
        var p0 = savRival.GetPartySlotAtIndex(0);
        p0.PID = 0x778899AA;
        p0.Nature = Nature.Adamant;
        p0.RefreshChecksum();
        savRival.SetPartySlotAtIndex(p0, 0);
        Ayuda.EscribirFixture(savRival, rutaRival);

        var fb = new FakeFirebase();
        fb.Jugadores.AddRange([Atacante, Rival]);
        fb.Snapshots[Rival] = RosterSnapshot.Construir(savRival, "Blanco");
        fb.AgregarPara(Atacante, "hermanas-43", Ayuda.Accion(AccionTipo.CardEffect, a =>
        {
            a.CardId = EfectosCartas.Neutralizador;
            a.CardName = "Neutralizador";
            a.CreatedBy = Atacante;
        }, "Negro"));

        var srvAtacante = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        srvAtacante.PedirObjetivoRival = (_, lista) => lista[0].Ubicacion;
        srvAtacante.PedirNaturaleza = _ => Nature.Timid;
        var res1 = await srvAtacante.ProcesarColaAsync(LockeId, Atacante, rutaAtacante);
        Assert.Equal(AccionEstado.Aplicada, res1.Single().Estado);

        var srvRival = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        var res2 = await srvRival.ProcesarColaAsync(LockeId, Rival, rutaRival);
        Assert.True(res2.Single().Estado == AccionEstado.Aplicada, $"{res2.Single().ResultMessage} | {res2.Single().ErrorMessage}");

        var leido = SaveUtil.GetSaveFile(rutaRival)!.GetPartySlotAtIndex(0);
        Assert.Equal(Nature.Timid, leido.Nature);
        Assert.Equal(0, leido.IV_ATK);
    }

    [Fact]
    public async Task RoboPokemon_UnicoEnEquipoConReemplazoEnCaja_Y_NinjaskShedinjaMismoPid()
    {
        var rutaAtacante = Ayuda.SaveEnBlancoExportable(GameVersion.B, 25);
        var rutaRival = Ayuda.SaveEnBlancoExportable(GameVersion.B, 291); // Ninjask en equipo (único)
        var savRival = SaveUtil.GetSaveFile(rutaRival)!;
        var ninjask = savRival.GetPartySlotAtIndex(0);
        ninjask.PID = 0xCAFEBABE;
        ninjask.RefreshChecksum();
        savRival.SetPartySlotAtIndex(ninjask, 0);

        // Shedinja (#292) en caja 0 con el MISMO PID
        var shedinja = savRival.BlankPKM;
        shedinja.Species = 292;
        shedinja.PID = 0xCAFEBABE;
        shedinja.Version = savRival.Version;
        shedinja.CurrentLevel = 25;
        shedinja.Stat_Level = 25;
        var pi = savRival.Personal.GetFormEntry(292, 0);
        shedinja.EXP = Experience.GetEXP(25, (byte)pi.EXPGrowth);
        shedinja.OriginalTrainerName = savRival.OT;
        shedinja.RefreshChecksum();
        savRival.SetBoxSlotAtIndex(shedinja, 0, 0);
        Ayuda.EscribirFixture(savRival, rutaRival);

        var fb = new FakeFirebase();
        fb.Jugadores.AddRange([Atacante, Rival]);
        fb.Snapshots[Rival] = RosterSnapshot.Construir(savRival, "Negro");
        fb.AgregarPara(Atacante, "robo-ninjask", Ayuda.Accion(AccionTipo.CardEffect, a =>
        {
            a.CardId = EfectosCartas.RoboPokemon;
            a.CardName = "Robo Pokémon";
            a.CreatedBy = Atacante;
        }, "Negro"));

        var srvAtacante = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        srvAtacante.PedirObjetivoRival = (_, lista) => lista.First(o => o.Species == 291).Ubicacion;
        var res1 = await srvAtacante.ProcesarColaAsync(LockeId, Atacante, rutaAtacante);
        Assert.Equal(AccionEstado.Aplicada, res1.Single().Estado);

        var srvRival = Ayuda.Servicio(fb, Ayuda.DirDatosTemporal(), fixtures: true);
        var res2 = await srvRival.ProcesarColaAsync(LockeId, Rival, rutaRival);
        Assert.True(res2.Single().Estado == AccionEstado.Aplicada, $"{res2.Single().ResultMessage} | {res2.Single().ErrorMessage}");

        var rivalDespues = SaveUtil.GetSaveFile(rutaRival)!;
        var enSlot0 = rivalDespues.GetPartySlotAtIndex(0);
        Assert.Equal(292, enSlot0.Species);
        Assert.True(enSlot0.Stat_HPMax > 0);
        Assert.True(enSlot0.Stat_HPCurrent > 0);

        var res3 = await srvAtacante.ProcesarColaAsync(LockeId, Atacante, rutaAtacante);
        Assert.True(res3.Single().Estado == AccionEstado.Aplicada, $"{res3.Single().ResultMessage} | {res3.Single().ErrorMessage}");
        Assert.Equal(291, SaveUtil.GetSaveFile(rutaAtacante)!.GetPartySlotAtIndex(1).Species);
    }
}
