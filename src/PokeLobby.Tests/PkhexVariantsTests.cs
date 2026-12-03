using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using PokeLobby.PokeLocke;
using PokeLobby.Watcher;
using Xunit;

namespace PokeLobby.Tests;

public class PkhexVariantsTests
{
    [Theory]
    [InlineData("USUM Expanded", "Mi partida", @"C:\roms\juego.3ds", PkhexVariants.USUM_GEN7_EXPANSION)]
    [InlineData("US", "USUM Expanded Locke", @"C:\roms\juego.3ds", PkhexVariants.USUM_GEN7_EXPANSION)]
    [InlineData("", "Ultrasol", @"C:\roms\Pokemon_USUM_Expanded.3ds", PkhexVariants.USUM_GEN7_EXPANSION)]
    [InlineData("US", "Ultrasol normal", @"C:\roms\Pokemon_UltraSun.3ds", null)]
    public void ObtenerVarianteParaRom_DetectaUsumExpanded(string detectedGame, string name, string romPath, string? esperada)
    {
        var rom = new RomEntry
        {
            DetectedGame = detectedGame,
            Name = name,
            RomPath = romPath,
        };

        Assert.Equal(esperada, PkhexVariants.ObtenerVarianteParaRom(rom));
    }

    [Fact]
    public void MegapiedrasExtra_IncluyeDarkrainitaYOtrasNuevas()
    {
        var extra = PkhexVariants.MegapiedrasExtra(PkhexVariants.USUM_GEN7_EXPANSION);
        Assert.Equal(46, extra.Count);
        Assert.Contains(extra, m => m.Id == 1023 && m.NombreEs == "Darkrainita");
        Assert.Contains(extra, m => m.Id == 995 && m.NombreEs == "Raichunita X");
        Assert.Contains(extra, m => m.Id == 517 && m.NombreEs == "Zygardita");
        Assert.Empty(PkhexVariants.MegapiedrasExtra(null));
    }

    [Fact]
    public void BuscarYValidarObjetoDeVariante()
    {
        Assert.Equal(1023, PkhexVariants.BuscarObjetoDeVariante(PkhexVariants.USUM_GEN7_EXPANSION, "Darkrainita"));
        Assert.Equal(1023, PkhexVariants.BuscarObjetoDeVariante(PkhexVariants.USUM_GEN7_EXPANSION, "Darkranite"));
        Assert.True(PkhexVariants.EsObjetoDeVariante(PkhexVariants.USUM_GEN7_EXPANSION, 1023));
        Assert.True(PkhexVariants.EsObjetoDeVariante(PkhexVariants.USUM_GEN7_EXPANSION, 517));
        Assert.False(PkhexVariants.EsObjetoDeVariante(PkhexVariants.USUM_GEN7_EXPANSION, 656)); // Charizardita X (vanilla)
        Assert.False(PkhexVariants.EsObjetoDeVariante(null, 1023));
    }

    [Fact]
    public void MotorUsumExpansionAislado_SoportaEspeciesMovimientosYHabilidadesDeExpansion()
    {
        var raiz = AppContext.BaseDirectory;
        string? motorDll = null;
        string? pkhexVarDll = null;
        for (var i = 0; i < 8 && raiz is not null; i++)
        {
            var candMotor = Path.Combine(raiz, "LockeLauncher", "src", "PokeLobby.UsumExpansion", "bin", "Debug", "net10.0", "PokeLobby.UsumExpansion.dll");
            var candPkhex = Path.Combine(raiz, "PokeLobby.Launcher", "current", "vendor", "PKHeX-Variantes", "USUM-Gen7Expansion", "PKHeX.Core.dll");
            if (File.Exists(candMotor) && File.Exists(candPkhex))
            {
                motorDll = candMotor;
                pkhexVarDll = candPkhex;
                break;
            }
            raiz = Path.GetDirectoryName(raiz.TrimEnd(Path.DirectorySeparatorChar));
        }

        Assert.NotNull(motorDll);
        Assert.NotNull(pkhexVarDll);

        var alc = new TestUsumLoadContext(pkhexVarDll!);
        var asm = alc.LoadFromAssemblyPath(motorDll!);
        var engine = asm.GetType("PokeLobby.UsumExpansion.UsumExpansionEngine", throwOnError: true)!;

        var caps = ((ushort MaxSpecies, ushort MaxMove, int MaxAbility, int MaxItem))
            engine.GetMethod("DiagnosticoCapacidades", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
        Assert.Equal((ushort)1025, caps.MaxSpecies);
        Assert.Equal((ushort)920, caps.MaxMove);
        Assert.Equal(316, caps.MaxAbility);
        Assert.Equal(1023, caps.MaxItem);

        var hab = ((bool Ok, int AbilityLeida))
            engine.GetMethod("ProbarHabilidadAlta", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [300])!;
        Assert.True(hab.Ok);
        Assert.Equal(300, hab.AbilityLeida);
    }

    private sealed class TestUsumLoadContext(string pkhexPath) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
            => string.Equals(assemblyName.Name, "PKHeX.Core", StringComparison.OrdinalIgnoreCase)
                ? LoadFromAssemblyPath(pkhexPath)
                : null;
    }
}
