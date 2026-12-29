using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PKHeX.Core;
using PokeLobby.PokeLocke;
using PokeLobby.Watcher;

namespace PokeLobby.LauncherUi;

public partial class MainWindow
{
    private RomEntry? _trackerRom;
    private TrackerRun? _trackerRun;
    private bool _actualizandoCombosTracker;
    private string? _mapaNodoSeleccionadoId;
    private string? _mapaCategoriaEspecial; // null | "gachapon" | "intercambio" | "otras"
    private RegionMapa? _mapaRegionRaiz;
    private RegionMapa? _mapaRegionActual;
    private double _mapaZoomRelativo = 1.0;
    private string? _mapaZonaEnfoque;
    private bool _mapaArrastrando;
    private bool _mapaMovioEnArrastre;
    private Point _mapaInicioArrastre;
    private double _mapaInicioTx;
    private double _mapaInicioTy;
    private readonly List<FrameworkElement> _mapaPinesCompensados = [];
    private readonly List<FrameworkElement> _mapaEtiquetasZoom = [];

    /// <summary>Muestra el resumen rápido del Tracker en la tarjeta Hero de Inicio (medallas, vivos, bajas).</summary>
    private void ActualizarResumenTrackerHero(RomEntry? rom)
    {
        if (rom is null || string.IsNullOrWhiteSpace(rom.RomPath))
        {
            PanelHeroTrackerResumen.Visibility = Visibility.Collapsed;
            return;
        }
        var run = TrackerStore.Cargar(_ajustes.DatosDir, rom.RomPath);
        if (!run.Inicializado && run.Entradas.Count == 0)
        {
            PanelHeroTrackerResumen.Visibility = Visibility.Collapsed;
            return;
        }
        var r = run.Resumen();
        TxtHeroMedallas.Text = $"{r.Medallas} medalla{(r.Medallas == 1 ? "" : "s")}";
        TxtHeroVivos.Text = $"{r.Vivos} vivo{(r.Vivos == 1 ? "" : "s")}";
        TxtHeroBajas.Text = $"{r.Muertes} baja{(r.Muertes == 1 ? "" : "s")}";
        PanelHeroTrackerResumen.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Sincroniza el Tracker local de la ROM con el archivo .sav (soporta PKHeX estándar y
    /// USUM-Gen7Expansion) y sube el resumen NUMÉRICO (sin spoilers) a Firebase si hay locke activo.
    /// </summary>
    private async Task SincronizarTrackerSaveAsync(string? rutaSave, RomEntry? rom = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(rutaSave) || !File.Exists(rutaSave)) return;
            if (rutaSave.EndsWith(".rxdata", StringComparison.OrdinalIgnoreCase)) return;

            rom ??= RomParaSave(rutaSave);
            if (rom is null || string.IsNullOrWhiteSpace(rom.RomPath)) return;

            var run = TrackerStore.Cargar(_ajustes.DatosDir, rom.RomPath);
            TrackerDiff? diff = null;

            if (string.Equals(PkhexVariants.ObtenerVarianteParaRom(rom), PkhexVariants.USUM_GEN7_EXPANSION, StringComparison.OrdinalIgnoreCase)
                && UsumExpansionHost.Disponible(_ajustes.VendorDir))
            {
                var res = UsumExpansionHost.SincronizarTracker(_ajustes.VendorDir, rutaSave, run);
                if (res is null) return;
                run = res.Value.Run;
                diff = res.Value.Diff;
            }
            else
            {
                var sav = SaveUtil.GetSaveFile(rutaSave);
                if (sav is null) return;
                diff = NuzlockeTrackerService.SincronizarConSave(run, sav);
            }

            TrackerStore.Guardar(_ajustes.DatosDir, run);

            if (diff.Eventos.Count > 0)
            {
                foreach (var ev in diff.Eventos)
                    Log("  📊 " + ev);
            }

            // Subir solo el resumen numérico a Firebase (cero spoilers de especies/rutas), únicamente si la ROM está vinculada al locke activo
            if (_firebase is not null && !string.IsNullOrWhiteSpace(_lockeId) && !string.IsNullOrWhiteSpace(_playerTag))
            {
                var lockeDeRom = _vinculos.LockeDeRom(rom.RomPath);
                if (string.Equals(lockeDeRom, _lockeId, StringComparison.Ordinal))
                {
                    await _firebase.GuardarTrackerSummaryAsync(_lockeId, _playerTag, run.Resumen());
                }
            }

            if (ReferenceEquals(rom, RomDeLaUltimaPartida()) || string.Equals(rom.RomPath, RomDeLaUltimaPartida()?.RomPath, StringComparison.OrdinalIgnoreCase))
                ActualizarResumenTrackerHero(rom);

            if (_seccionActual == "tracker" && _trackerRom is not null
                && string.Equals(_trackerRom.RomPath, rom.RomPath, StringComparison.OrdinalIgnoreCase))
            {
                _trackerRun = run;
                RenderizarTracker();
            }
        }
        catch (Exception ex)
        {
            Log("Tracker: " + ex.Message);
        }
    }

    /// <summary>Prepara y carga la pestaña Tracker cuando el usuario entra en ella.</summary>
    private async Task AbrirVistaTrackerAsync()
    {
        _actualizandoCombosTracker = true;
        try
        {
            CmbTrackerRom.Items.Clear();
            foreach (var rom in _biblioteca)
                CmbTrackerRom.Items.Add(new ComboBoxItem { Content = rom.Name, Tag = rom });

            if (_trackerRom is null || !_biblioteca.Any(r => string.Equals(r.RomPath, _trackerRom.RomPath, StringComparison.OrdinalIgnoreCase)))
                _trackerRom = RomDeLaUltimaPartida() ?? _biblioteca.FirstOrDefault();

            var idx = _trackerRom is null ? -1 : _biblioteca.FindIndex(r => string.Equals(r.RomPath, _trackerRom.RomPath, StringComparison.OrdinalIgnoreCase));
            CmbTrackerRom.SelectedIndex = idx;
        }
        finally
        {
            _actualizandoCombosTracker = false;
        }

        await CargarTrackerDeRomActualAsync(sincronizarSiVacio: true);
    }

    private async Task CargarTrackerDeRomActualAsync(bool sincronizarSiVacio)
    {
        if (_trackerRom is null)
        {
            _trackerRun = null;
            RenderizarTracker();
            return;
        }

        _trackerRun = TrackerStore.Cargar(_ajustes.DatosDir, _trackerRom.RomPath);
        if (sincronizarSiVacio && !_trackerRun.Inicializado)
        {
            var save = ResolverSavePath(_trackerRom);
            if (save is not null && File.Exists(save))
            {
                await SincronizarTrackerSaveAsync(save, _trackerRom);
                _trackerRun = TrackerStore.Cargar(_ajustes.DatosDir, _trackerRom.RomPath);
            }
        }

        PoblarComboCajaCementerio();
        RenderizarTracker();
    }

    private void PoblarComboCajaCementerio()
    {
        _actualizandoCombosTracker = true;
        try
        {
            CmbTrackerCajaRip.Items.Clear();
            var total = _trackerRun?.TotalCajas > 0 ? _trackerRun.TotalCajas : 18;
            CmbTrackerCajaRip.Items.Add(new ComboBoxItem { Content = $"Automática (Caja {total})", Tag = -1 });
            for (var i = 0; i < total; i++)
                CmbTrackerCajaRip.Items.Add(new ComboBoxItem { Content = $"Caja {i + 1}", Tag = i });

            var sel = _trackerRun?.CajaCementerio ?? -1;
            CmbTrackerCajaRip.SelectedIndex = sel >= 0 && sel < total ? sel + 1 : 0;
        }
        finally
        {
            _actualizandoCombosTracker = false;
        }
    }

    private void TxtTrkFiltro_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtTrkFiltroHint.Visibility = string.IsNullOrEmpty(TxtTrkFiltro.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RenderizarListasTracker();
    }

    private void ActualizarMedallasPuntos(int medallas)
    {
        PanelTrkMedallasPuntos.Children.Clear();
        var total = medallas > 8 ? 16 : 8;
        var llenas = Math.Clamp(medallas, 0, total);
        var colorLleno = (Brush)FindResource("ColorAviso");
        var colorVacio = (Brush)FindResource("ColorPanelContainerHighest");
        var bordeVacio = (Brush)FindResource("ColorBordeVariant");
        for (var i = 0; i < total; i++)
        {
            PanelTrkMedallasPuntos.Children.Add(new Ellipse
            {
                Width = total > 8 ? 8 : 10,
                Height = total > 8 ? 8 : 10,
                Fill = i < llenas ? colorLleno : colorVacio,
                Stroke = i < llenas ? colorLleno : bordeVacio,
                StrokeThickness = 1,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        TxtTrkMedallas.Text = $"{medallas}/{total}";
    }

    private void RenderizarListasTracker()
    {
        ListaTrkRutas.Children.Clear();
        ListaTrkCementerio.Children.Clear();
        TxtTrkRutasVacio.Visibility = Visibility.Collapsed;
        TxtTrkCementerioVacio.Visibility = Visibility.Collapsed;

        if (_trackerRom is null || _trackerRun is null)
        {
            TxtTrkRutasVacio.Text = "Añade una ROM en la Biblioteca para empezar a usar el Tracker.";
            TxtTrkRutasVacio.Visibility = Visibility.Visible;
            TxtTrkCementerioVacio.Text = "Sin bajas registradas.";
            TxtTrkCementerioVacio.Visibility = Visibility.Visible;
            TxtTrkCementerioCount.Text = "";
            return;
        }

        var filtro = (TxtTrkFiltro.Text ?? "").Trim();
        bool Coincide(EntradaTracker e)
        {
            if (filtro.Length == 0) return true;
            return (e.Ruta?.Contains(filtro, StringComparison.OrdinalIgnoreCase) ?? false)
                || (e.Nickname?.Contains(filtro, StringComparison.OrdinalIgnoreCase) ?? false)
                || (e.SpeciesName?.Contains(filtro, StringComparison.OrdinalIgnoreCase) ?? false);
        }

        // 1) Rutas y capturas (3 por fila)
        if (_trackerRun.Entradas.Count == 0)
        {
            TxtTrkRutasVacio.Text = "Todavía no hay registros. Pulsa «🔄 Sincronizar .sav» para importar tu partida.";
            TxtTrkRutasVacio.Visibility = Visibility.Visible;
        }
        else
        {
            var ordenadas = _trackerRun.Entradas
                .Where(Coincide)
                .OrderByDescending(e => e.CapturadoEn)
                .ToList();
            if (ordenadas.Count == 0)
            {
                TxtTrkRutasVacio.Text = $"Sin resultados para «{filtro}».";
                TxtTrkRutasVacio.Visibility = Visibility.Visible;
            }
            else
            {
                foreach (var entrada in ordenadas)
                    ListaTrkRutas.Children.Add(CrearFilaRutaTracker(entrada));
            }
        }

        // 2) Cementerio (3 por fila)
        var todosMuertos = _trackerRun.Entradas
            .Where(e => e.Estado == TrackerEstado.Muerto)
            .OrderByDescending(e => e.MuertoEn ?? e.CapturadoEn)
            .ToList();
        TxtTrkCementerioCount.Text = todosMuertos.Count == 1
            ? "1 baja registrada"
            : $"{todosMuertos.Count} bajas registradas";

        if (todosMuertos.Count == 0)
        {
            TxtTrkCementerioVacio.Text = "🎉 ¡Ninguna baja hasta ahora! Tu cementerio está vacío.";
            TxtTrkCementerioVacio.Visibility = Visibility.Visible;
        }
        else
        {
            var muertosFiltrados = todosMuertos.Where(Coincide).ToList();
            if (muertosFiltrados.Count == 0)
            {
                TxtTrkCementerioVacio.Text = $"Sin bajas que coincidan con «{filtro}».";
                TxtTrkCementerioVacio.Visibility = Visibility.Visible;
            }
            else
            {
                foreach (var caido in muertosFiltrados)
                    ListaTrkCementerio.Children.Add(CrearFilaCementerio(caido));
            }
        }
    }

    private void RenderizarTracker()
    {
        if (_trackerRom is null || _trackerRun is null)
        {
            ActualizarMedallasPuntos(0);
            TxtTrkCapturas.Text = "0";
            TxtTrkVivos.Text = "0";
            TxtTrkMuertes.Text = "0";
            RenderizarListasTracker();
            RenderizarMapaRegion();
            return;
        }

        var res = _trackerRun.Resumen();
        ActualizarMedallasPuntos(res.Medallas);
        TxtTrkCapturas.Text = res.Capturas.ToString();
        TxtTrkVivos.Text = res.Vivos.ToString();
        TxtTrkMuertes.Text = res.Muertes.ToString();

        RenderizarListasTracker();

        // 3) Mapa interactivo regional
        RenderizarMapaRegion();
    }

    private static async Task CargarSpriteTrackerAsync(int species, bool shiny, Image destino)
    {
        if (species <= 0) return;
        var bmp = await SpritesPokemon.ObtenerAsync(species, shiny);
        if (bmp is not null) destino.Source = bmp;
    }

    private Border CrearFilaRutaTracker(EntradaTracker e)
    {
        var esMuerto = e.Estado == TrackerEstado.Muerto;
        var esFallada = e.Estado == TrackerEstado.Fallada;

        var borde = new Border
        {
            Background = esMuerto
                ? new SolidColorBrush(Color.FromRgb(29, 22, 26))
                : (Brush)FindResource("ColorPanelContainerHigh"),
            BorderBrush = esMuerto
                ? new SolidColorBrush(Color.FromRgb(82, 42, 48))
                : esFallada
                    ? new SolidColorBrush(Color.FromRgb(102, 74, 30))
                    : (Brush)FindResource("ColorBordeVariant"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12),
            Margin = new Thickness(6, 0, 6, 12),
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Frame cuadrado más grande para el sprite
        var frameSprite = new Border
        {
            Width = 76,
            Height = 76,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromRgb(11, 15, 23)),
            BorderBrush = (Brush)FindResource("ColorBordeVariant"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ClipToBounds = true,
        };
        if (e.Species > 0)
        {
            var img = new Image
            {
                Width = 68,
                Height = 68,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = esMuerto ? 0.42 : 1.0,
            };
            _ = CargarSpriteTrackerAsync(e.Species, e.Shiny, img);
            frameSprite.Child = img;
        }
        else
        {
            frameSprite.Child = new TextBlock
            {
                Text = "❌",
                FontSize = 24,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }
        Grid.SetColumn(frameSprite, 0);
        grid.Children.Add(frameSprite);

        // Columna derecha: ruta + nivel / nombre / estado / acción
        var info = new DockPanel { LastChildFill = false };

        // Fila 1: Ruta (izq) + Nivel (der)
        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 3) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topRow.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(e.Ruta) ? "Zona desconocida" : e.Ruta,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = esFallada
                ? (Brush)FindResource("ColorAviso")
                : esMuerto
                    ? (Brush)FindResource("ColorTextoSuave")
                    : (Brush)FindResource("AcentoBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!esFallada && e.Level > 0)
        {
            var nvTxt = new TextBlock
            {
                Text = $"Nv. {e.Level}",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("ColorTexto"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            };
            Grid.SetColumn(nvTxt, 1);
            topRow.Children.Add(nvTxt);
        }
        DockPanel.SetDock(topRow, Dock.Top);
        info.Children.Add(topRow);

        // Fila 2: Nombre / mote
        var tieneMote = !string.IsNullOrWhiteSpace(e.Nickname)
            && !string.IsNullOrWhiteSpace(e.SpeciesName)
            && !string.Equals(e.Nickname, e.SpeciesName, StringComparison.OrdinalIgnoreCase);
        var tituloPkm = esFallada
            ? (string.IsNullOrWhiteSpace(e.Nickname) ? "Ruta fallada" : e.Nickname)
            : (tieneMote ? $"{e.SpeciesName} · \"{e.Nickname}\"" : (string.IsNullOrWhiteSpace(e.Nickname) ? e.SpeciesName : e.Nickname))
              + (e.Shiny ? " ✨" : "");

        var nombreTxt = new TextBlock
        {
            Text = tituloPkm,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = esMuerto
                ? (Brush)FindResource("ColorTextoSuave")
                : (Brush)FindResource("ColorTexto"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 0, 4),
        };
        DockPanel.SetDock(nombreTxt, Dock.Top);
        info.Children.Add(nombreTxt);

        // Fila 3: Estado con punto de color + ubicación
        var (estadoColor, estadoBase) = e.Estado switch
        {
            TrackerEstado.Vivo => ((Brush)FindResource("ColorOk"), "Vivo"),
            TrackerEstado.Muerto => ((Brush)FindResource("ColorError"), "Caído"),
            TrackerEstado.Fallada => ((Brush)FindResource("ColorAviso"), "Fallada"),
            _ => ((Brush)FindResource("ColorTextoSuave"), e.Estado),
        };
        var ubicacion = esFallada
            ? ""
            : esMuerto
                ? " · Cementerio"
                : e.EnEquipo
                    ? " · Equipo"
                    : e.Box >= 0
                        ? $" · Caja {e.Box + 1}"
                        : "";
        var extra = e.Origen switch
        {
            TrackerOrigen.Gachapon => " · Gachapón",
            TrackerOrigen.Intercambio => " · Intercambio",
            _ => "",
        };
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        statusRow.Children.Add(new Ellipse
        {
            Width = 7,
            Height = 7,
            Fill = estadoColor,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        statusRow.Children.Add(new TextBlock
        {
            Text = estadoBase + ubicacion + extra,
            FontSize = 11,
            Foreground = esMuerto ? new SolidColorBrush(Color.FromRgb(235, 145, 145)) : (Brush)FindResource("ColorTextoSuave"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        DockPanel.SetDock(statusRow, Dock.Top);
        info.Children.Add(statusRow);

        // Fila 4 (inferior): botón compacto de acción
        var btnAccion = new Button
        {
            Padding = new Thickness(8, 3, 8, 3),
            FontSize = 10.5,
            Margin = new Thickness(0, 8, 0, 0),
            Background = (Brush)FindResource("ColorPanelContainer"),
            BorderBrush = (Brush)FindResource("ColorBordeVariant"),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left,
            Cursor = Cursors.Hand,
        };
        if (e.Estado == TrackerEstado.Vivo && e.Pid != 0)
        {
            btnAccion.Content = "💀 Marcar caído";
            btnAccion.Click += async (_, _) => await MarcarCaidoDesdeUiAsync(e.Pid);
        }
        else if (e.Estado == TrackerEstado.Muerto && e.Pid != 0)
        {
            btnAccion.Content = "↩ Deshacer";
            btnAccion.Click += async (_, _) => await DeshacerMuerteDesdeUiAsync(e.Pid);
        }
        else if (e.Estado == TrackerEstado.Fallada)
        {
            btnAccion.Content = "🗑 Quitar";
            btnAccion.Click += async (_, _) => await EliminarRutaFalladaDesdeUiAsync(e.Id);
        }
        else
        {
            btnAccion.Visibility = Visibility.Collapsed;
        }
        DockPanel.SetDock(btnAccion, Dock.Bottom);
        info.Children.Add(btnAccion);

        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        borde.Child = grid;
        return borde;
    }

    private Border CrearFilaCementerio(EntradaTracker e)
    {
        var borde = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(30, 20, 24)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(92, 42, 48)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Margin = new Thickness(6, 0, 6, 12),
        };

        var stack = new StackPanel();

        // Cabecera: sprite a la izquierda + nombre/ruta a la derecha
        var header = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var frameSprite = new Border
        {
            Width = 64,
            Height = 64,
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromRgb(11, 15, 23)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(75, 36, 42)),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
        };
        if (e.Species > 0)
        {
            var img = new Image
            {
                Width = 56,
                Height = 56,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.52,
            };
            _ = CargarSpriteTrackerAsync(e.Species, e.Shiny, img);
            frameSprite.Child = img;
        }
        Grid.SetColumn(frameSprite, 0);
        header.Children.Add(frameSprite);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var tieneMote = !string.IsNullOrWhiteSpace(e.Nickname)
            && !string.IsNullOrWhiteSpace(e.SpeciesName)
            && !string.Equals(e.Nickname, e.SpeciesName, StringComparison.OrdinalIgnoreCase);
        titleStack.Children.Add(new TextBlock
        {
            Text = (tieneMote ? $"{e.SpeciesName} · \"{e.Nickname}\"" : e.Nickname) + (e.Shiny ? " ✨" : ""),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("ColorTexto"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = $"Nv. {e.Level} · {e.Ruta}",
            FontSize = 11.5,
            Foreground = (Brush)FindResource("ColorTextoSuave"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 0),
        });
        Grid.SetColumn(titleStack, 1);
        header.Children.Add(titleStack);
        stack.Children.Add(header);

        // Causa de muerte
        stack.Children.Add(new TextBlock
        {
            Text = e.MotivoMuerte ?? "Desconocido",
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromRgb(239, 145, 145)),
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 30,
            Margin = new Thickness(0, 0, 0, 10),
        });

        // Pie con separador
        var footer = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(65, 34, 40)),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
        };
        var footerRow = new DockPanel();
        var btnDeshacer = new Button
        {
            Content = "↩ Deshacer baja",
            Padding = new Thickness(10, 4, 10, 4),
            FontSize = 11,
            Background = (Brush)FindResource("ColorPanelContainerHigh"),
            BorderBrush = (Brush)FindResource("ColorBordeVariant"),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
        };
        btnDeshacer.Click += async (_, _) => await DeshacerMuerteDesdeUiAsync(e.Pid);
        DockPanel.SetDock(btnDeshacer, Dock.Right);
        footerRow.Children.Add(btnDeshacer);

        footerRow.Children.Add(new TextBlock
        {
            Text = e.MuertoEn is { } ms && ms > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("dd MMM · HH:mm")
                : "",
            FontSize = 10.5,
            Foreground = (Brush)FindResource("ColorTextoSuave"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        footer.Child = footerRow;
        stack.Children.Add(footer);

        borde.Child = stack;
        return borde;
    }

    // ─────────────────────────── Mapa regional interactivo ───────────────────────────

    private void RenderizarMapaRegion()
    {
        CanvasTrkMapa.Children.Clear();
        WrapTrkMapaOtrasZonas.Children.Clear();
        WrapTrkMapaZonas.Children.Clear();
        _mapaPinesCompensados.Clear();
        _mapaEtiquetasZoom.Clear();

        if (_trackerRom is null || _trackerRun is null)
        {
            _mapaRegionRaiz = null;
            _mapaRegionActual = null;
            TxtTrkMapaRegion.Text = "Mapa de la región";
            TxtTrkMapaSubtitulo.Text = "Selecciona una ROM en el Tracker para ver su mapa.";
            ListaTrkMapaDetalle.Children.Clear();
            BtnTrkMapaMarcarFallada.Visibility = Visibility.Collapsed;
            return;
        }

        var regionRaiz = MapaRegionTracker.DetectarRegion(_trackerRom);
        var cambioRegionRaiz = !string.Equals(_mapaRegionRaiz?.Nombre, regionRaiz.Nombre, StringComparison.Ordinal);
        _mapaRegionRaiz = regionRaiz;
        if (cambioRegionRaiz || _mapaRegionActual is null)
        {
            _mapaRegionActual = regionRaiz;
            _mapaZoomRelativo = 1.0;
            _mapaZonaEnfoque = null;
            _mapaCategoriaEspecial = null;
        }

        var region = _mapaRegionActual;
        TxtTrkMapaRegion.Text = $"Mapa de {region.Nombre}";
        TxtTrkMapaSubtitulo.Text = $"{region.Subtitulo} · Amplía o pulsa una zona/ruta para ver capturas y bajas.";

        // Botones rápidos de islas / zonas (en Alola abre el mapa dedicado de cada isla)
        if (regionRaiz.ZonasEnfoque is { Count: > 0 } zonas)
        {
            var btnTodo = CrearBotonZonaMapa("🗺 Toda la región", _mapaZonaEnfoque is null);
            btnTodo.Click += (_, _) => EnfocarZonaMapa(null);
            WrapTrkMapaZonas.Children.Add(btnTodo);

            foreach (var z in zonas)
            {
                var zonaLocal = z;
                var btnZ = CrearBotonZonaMapa(z.Nombre, string.Equals(_mapaZonaEnfoque, z.Nombre, StringComparison.Ordinal));
                btnZ.Click += (_, _) => EnfocarZonaMapa(zonaLocal);
                WrapTrkMapaZonas.Children.Add(btnZ);
            }
        }

        var (porNodo, gachapon, intercambios, otras) = MapaRegionTracker.EmparejarEntradas(region, _trackerRun.Entradas, regionRaiz);

        var w = region.AnchoCanvas;
        var h = region.AltoCanvas;
        CanvasTrkMapa.Width = w;
        CanvasTrkMapa.Height = h;

        // Imagen oficial del mapa regional
        var bgImg = new Image
        {
            Width = w,
            Height = h,
            Stretch = Stretch.Fill,
            Source = new System.Windows.Media.Imaging.BitmapImage(new Uri($"pack://application:,,,/{region.ImagenRecurso}")),
        };
        RenderOptions.SetBitmapScalingMode(bgImg, region.EsPixelArt ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        CanvasTrkMapa.Children.Add(bgImg);

        // Sutil velo oscuro para que los marcadores y sprites destaquen sobre el mapa real
        CanvasTrkMapa.Children.Add(new Border
        {
            Width = w,
            Height = h,
            Background = new SolidColorBrush(Color.FromArgb(42, 8, 12, 22)),
            IsHitTestVisible = false,
        });

        var dicNodos = region.Nodos.ToDictionary(n => n.Id, StringComparer.Ordinal);

        // Selección inicial si aún no hay nodo clicado
        if (_mapaCategoriaEspecial is null && (_mapaNodoSeleccionadoId is null || !dicNodos.ContainsKey(_mapaNodoSeleccionadoId)))
        {
            var primeroConDatos = region.Nodos.FirstOrDefault(n => porNodo[n.Id].Count > 0);
            _mapaNodoSeleccionadoId = (primeroConDatos ?? region.Nodos[0]).Id;
        }

        // Nodos clicables en el mapa
        foreach (var nodo in region.Nodos)
        {
            var nx = nodo.U * w;
            var ny = nodo.V * h;
            var entradasNodo = porNodo[nodo.Id];
            var vivos = entradasNodo.Count(e => e.Estado == TrackerEstado.Vivo);
            var muertos = entradasNodo.Count(e => e.Estado == TrackerEstado.Muerto);
            var falladas = entradasNodo.Count(e => e.Estado == TrackerEstado.Fallada);

            Color fillColor = (vivos, muertos, falladas) switch
            {
                (> 0, > 0, _) => Color.FromRgb(245, 190, 72),   // Mixto (vivos + bajas)
                (> 0, 0, _) => Color.FromRgb(74, 225, 118),     // Vivo
                (0, > 0, _) => Color.FromRgb(255, 107, 107),    // Caído
                (0, 0, > 0) => Color.FromRgb(255, 167, 38),     // Fallada
                _ => Color.FromRgb(30, 41, 59),                 // Sin visitar
            };

            var tieneDatos = entradasNodo.Count > 0;
            var seleccionado = _mapaCategoriaEspecial is null && string.Equals(_mapaNodoSeleccionadoId, nodo.Id, StringComparison.Ordinal);
            var tam = tieneDatos ? 34.0 : (nodo.EsCiudad ? 13.0 : 10.0);
            if (seleccionado) tam += tieneDatos ? 6.0 : 4.0;

            var marker = new Grid
            {
                Width = tam,
                Height = tam,
                Cursor = Cursors.Hand,
                Opacity = tieneDatos || seleccionado ? 1.0 : 0.78,
                RenderTransformOrigin = new Point(0.5, 0.5),
                ToolTip = !tieneDatos
                    ? $"{nodo.Nombre} (sin capturas)"
                    : $"{nodo.Nombre} — {vivos} vivo(s), {muertos} baja(s)" + (falladas > 0 ? $", {falladas} fallada(s)" : ""),
            };

            var shape = new Border
            {
                CornerRadius = new CornerRadius(tieneDatos ? (nodo.EsCiudad ? 10 : tam / 2) : tam / 2),
                Background = new SolidColorBrush(tieneDatos ? Color.FromArgb(238, 12, 16, 28) : Color.FromArgb(200, 18, 25, 38)),
                BorderBrush = seleccionado
                    ? Brushes.White
                    : new SolidColorBrush(tieneDatos ? fillColor : Color.FromArgb(180, 203, 213, 225)),
                BorderThickness = new Thickness(seleccionado ? 2.6 : (tieneDatos ? 2.2 : 1.3)),
                Effect = tieneDatos || seleccionado
                    ? new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = seleccionado ? Colors.White : fillColor,
                        BlurRadius = seleccionado ? 12 : 8,
                        ShadowDepth = 0,
                        Opacity = seleccionado ? 0.55 : 0.40,
                    }
                    : null,
            };
            marker.Children.Add(shape);

            var monPrincipal = entradasNodo.FirstOrDefault(x => x.Species > 0 && x.Estado == TrackerEstado.Vivo)
                ?? entradasNodo.FirstOrDefault(x => x.Species > 0);
            if (monPrincipal is not null)
            {
                var miniImg = new Image
                {
                    Width = tam - 4,
                    Height = tam - 4,
                    Stretch = Stretch.Uniform,
                    Opacity = monPrincipal.Estado == TrackerEstado.Muerto ? 0.48 : 1.0,
                    IsHitTestVisible = false,
                };
                _ = CargarSpriteTrackerAsync(monPrincipal.Species, monPrincipal.Shiny, miniImg);
                marker.Children.Add(miniImg);
            }

            if (entradasNodo.Count > 1)
            {
                var badgeCount = new Border
                {
                    Background = new SolidColorBrush(fillColor),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(12, 16, 28)),
                    BorderThickness = new Thickness(1.2),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(4, 0, 4, 0),
                    MinWidth = 16,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -7, -7, 0),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = entradasNodo.Count.ToString(),
                        FontSize = 9,
                        FontWeight = FontWeights.Bold,
                        Foreground = new SolidColorBrush(Color.FromRgb(10, 14, 24)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                };
                marker.Children.Add(badgeCount);
            }

            marker.MouseEnter += (_, _) => { marker.Opacity = 1.0; if (!seleccionado) shape.BorderBrush = Brushes.White; };
            marker.MouseLeave += (_, _) =>
            {
                marker.Opacity = tieneDatos || seleccionado ? 1.0 : 0.78;
                if (!seleccionado) shape.BorderBrush = new SolidColorBrush(tieneDatos ? fillColor : Color.FromArgb(180, 203, 213, 225));
            };

            marker.MouseLeftButtonDown += (_, ev) =>
            {
                ev.Handled = true;
                _mapaCategoriaEspecial = null;
                _mapaNodoSeleccionadoId = nodo.Id;
                RenderizarMapaRegion();
            };

            Canvas.SetLeft(marker, nx - tam / 2);
            Canvas.SetTop(marker, ny - tam / 2);
            CanvasTrkMapa.Children.Add(marker);
            _mapaPinesCompensados.Add(marker);

            // Etiqueta flotante estilo pill: siempre visible en el nodo seleccionado, y en nodos con datos al ampliar
            if (seleccionado || tieneDatos)
            {
                var textoEtiqueta = seleccionado && monPrincipal is not null
                    ? $"{nodo.Nombre} · {monPrincipal.Nickname}"
                    : nodo.Nombre;
                var label = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(232, 10, 14, 25)),
                    BorderBrush = seleccionado
                        ? Brushes.White
                        : new SolidColorBrush(Color.FromArgb(150, fillColor.R, fillColor.G, fillColor.B)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2, 7, 2),
                    IsHitTestVisible = false,
                    RenderTransformOrigin = new Point(0.5, 0),
                    Effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        Color = Colors.Black,
                        BlurRadius = 6,
                        ShadowDepth = 1,
                        Opacity = 0.55,
                    },
                    Child = new TextBlock
                    {
                        Text = textoEtiqueta,
                        FontSize = seleccionado ? 10.5 : 9.5,
                        FontWeight = seleccionado ? FontWeights.Bold : FontWeights.SemiBold,
                        Foreground = seleccionado ? Brushes.White : new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                    },
                };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(label, Math.Clamp(nx - label.DesiredSize.Width / 2, 4, w - 4 - label.DesiredSize.Width));
                var topY = ny + tam / 2 + 4;
                if (topY + label.DesiredSize.Height > h - 4)
                    topY = ny - tam / 2 - label.DesiredSize.Height - 4;
                Canvas.SetTop(label, Math.Max(4, topY));
                CanvasTrkMapa.Children.Add(label);
                _mapaPinesCompensados.Add(label);
                if (!seleccionado)
                    _mapaEtiquetasZoom.Add(label);
            }
        }

        if (cambioRegionRaiz)
            AplicarTransformacionMapa();
        else
            AplicarTransformacionMapa(MapaTranslateTransform.X, MapaTranslateTransform.Y);

        // Franja inferior: Gachapón, Intercambios y Otras zonas
        if (gachapon.Count == 0 && intercambios.Count == 0 && otras.Count == 0)
        {
            WrapTrkMapaOtrasZonas.Children.Add(new TextBlock
            {
                Text = "Ningún Pokémon de gachapón, intercambio ni zona fuera del mapa.",
                FontSize = 11,
                Foreground = (Brush)FindResource("ColorTextoSuave"),
                Margin = new Thickness(2, 2, 0, 0),
            });
        }
        else
        {
            if (gachapon.Count > 0)
                WrapTrkMapaOtrasZonas.Children.Add(CrearBotonCategoriaMapa($"🎰 Gachapón ({gachapon.Count})", "gachapon"));
            if (intercambios.Count > 0)
                WrapTrkMapaOtrasZonas.Children.Add(CrearBotonCategoriaMapa($"🔄 Intercambios ({intercambios.Count})", "intercambio"));
            if (otras.Count > 0)
                WrapTrkMapaOtrasZonas.Children.Add(CrearBotonCategoriaMapa($"🎁 Otras zonas / Regalos ({otras.Count})", "otras"));
        }

        // Panel lateral de detalle
        if (_mapaCategoriaEspecial == "gachapon")
        {
            MostrarDetalleMapa("🎰 Gachapón",
                "Pokémon obtenidos mediante tiradas de gachapón.",
                gachapon,
                permitirMarcarFallada: false);
        }
        else if (_mapaCategoriaEspecial == "intercambio")
        {
            MostrarDetalleMapa("🔄 Intercambios",
                "Pokémon recibidos por intercambio o robo.",
                intercambios,
                permitirMarcarFallada: false);
        }
        else if (_mapaCategoriaEspecial == "otras")
        {
            MostrarDetalleMapa("🎁 Otras zonas / Regalos",
                "Pokémon obtenidos por regalo o en zonas sin punto asignado en el mapa.",
                otras,
                permitirMarcarFallada: false);
        }
        else if (_mapaNodoSeleccionadoId is not null && dicNodos.TryGetValue(_mapaNodoSeleccionadoId, out var nodoSel))
        {
            var lista = porNodo[nodoSel.Id];
            var vivos = lista.Count(x => x.Estado == TrackerEstado.Vivo);
            var muertos = lista.Count(x => x.Estado == TrackerEstado.Muerto);
            var sub = lista.Count == 0
                ? "Todavía no hay Pokémon registrados en esta zona."
                : $"{vivos} vivo(s) · {muertos} baja(s)";
            MostrarDetalleMapa(nodoSel.Nombre, sub, lista, permitirMarcarFallada: lista.Count == 0);
        }
    }

    private Button CrearBotonCategoriaMapa(string texto, string categoria)
    {
        var activo = string.Equals(_mapaCategoriaEspecial, categoria, StringComparison.Ordinal);
        var btn = new Button
        {
            Content = texto,
            Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(0, 0, 8, 4),
            FontSize = 11.5,
            Style = (Style)FindResource(activo ? "BotonAcento" : typeof(Button)),
        };
        btn.Click += (_, _) =>
        {
            _mapaCategoriaEspecial = categoria;
            RenderizarMapaRegion();
        };
        return btn;
    }

    private void MostrarDetalleMapa(string titulo, string subtitulo, IReadOnlyList<EntradaTracker> entradas, bool permitirMarcarFallada)
    {
        TxtTrkMapaDetalleTitulo.Text = titulo;
        TxtTrkMapaDetalleSubtitulo.Text = subtitulo;
        BtnTrkMapaMarcarFallada.Visibility = permitirMarcarFallada ? Visibility.Visible : Visibility.Collapsed;
        BtnTrkMapaMarcarFallada.Tag = titulo;

        ListaTrkMapaDetalle.Children.Clear();
        if (entradas.Count == 0)
        {
            ListaTrkMapaDetalle.Children.Add(CrearTextoVacio("Sin capturas ni bajas registradas aquí."));
            return;
        }

        foreach (var e in entradas.OrderBy(x => x.Estado == TrackerEstado.Muerto ? 1 : 0).ThenByDescending(x => x.CapturadoEn))
        {
            var muerto = e.Estado == TrackerEstado.Muerto;
            var card = new Border
            {
                Background = muerto ? new SolidColorBrush(Color.FromRgb(36, 22, 26)) : (Brush)FindResource("ColorPanelContainer"),
                BorderBrush = muerto ? new SolidColorBrush(Color.FromRgb(110, 48, 54)) : (Brush)FindResource("ColorBordeVariant"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8),
            };

            var dock = new DockPanel { LastChildFill = true };
            if (e.Species > 0)
            {
                var img = new Image
                {
                    Width = 50,
                    Height = 50,
                    Stretch = Stretch.Uniform,
                    Opacity = muerto ? 0.45 : 1.0,
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                _ = CargarSpriteTrackerAsync(e.Species, e.Shiny, img);
                DockPanel.SetDock(img, Dock.Left);
                dock.Children.Add(img);
            }

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var prefijo = muerto ? "💀 " : e.Estado == TrackerEstado.Fallada ? "❌ " : "";
            info.Children.Add(new TextBlock
            {
                Text = prefijo + e.Nickname + (!string.Equals(e.Nickname, e.SpeciesName, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(e.SpeciesName) ? $" ({e.SpeciesName})" : ""),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("ColorTexto"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var origenBadge = e.Origen switch
            {
                TrackerOrigen.Gachapon => " · 🎰 Gachapón",
                TrackerOrigen.Intercambio => " · 🔄 Intercambio",
                _ => "",
            };
            info.Children.Add(new TextBlock
            {
                Text = e.Estado == TrackerEstado.Fallada
                    ? $"{e.Ruta} · Encuentro fallado"
                    : $"Nv{e.Level}{(e.Shiny ? " ✨" : "")}{origenBadge} · {(muerto ? (e.MotivoMuerte ?? "Caído") : (e.EnEquipo ? "Equipo" : e.Box >= 0 ? $"Caja {e.Box + 1}" : "Vivo"))}",
                FontSize = 11,
                Foreground = muerto ? new SolidColorBrush(Color.FromRgb(239, 140, 140)) : (Brush)FindResource("ColorTextoSuave"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 5),
            });

            var btn = new Button
            {
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = (Brush)FindResource("ColorPanelContainerHigh"),
                BorderBrush = (Brush)FindResource("ColorBordeVariant"),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
            };
            if (e.Estado == TrackerEstado.Vivo && e.Pid != 0)
            {
                btn.Content = "💀 Marcar caído";
                btn.Click += async (_, _) => await MarcarCaidoDesdeUiAsync(e.Pid);
                info.Children.Add(btn);
            }
            else if (muerto && e.Pid != 0)
            {
                btn.Content = "↩ Deshacer baja";
                btn.Click += async (_, _) => await DeshacerMuerteDesdeUiAsync(e.Pid);
                info.Children.Add(btn);
            }
            else if (e.Estado == TrackerEstado.Fallada)
            {
                btn.Content = "🗑 Quitar";
                btn.Click += async (_, _) => await EliminarRutaFalladaDesdeUiAsync(e.Id);
                info.Children.Add(btn);
            }

            dock.Children.Add(info);
            card.Child = dock;
            ListaTrkMapaDetalle.Children.Add(card);
        }
    }

    private async void BtnTrkMapaMarcarFallada_Click(object sender, RoutedEventArgs e)
    {
        if (_trackerRun is null || BtnTrkMapaMarcarFallada.Tag is not string ruta || string.IsNullOrWhiteSpace(ruta)) return;
        NuzlockeTrackerService.RegistrarRutaFallada(_trackerRun, ruta);
        await GuardarYRefrescarTrackerManualAsync();
    }

    private async Task MarcarCaidoDesdeUiAsync(uint pid)
    {
        if (_trackerRun is null) return;
        if (!NuzlockeTrackerService.MarcarCaido(_trackerRun, pid, "Manual")) return;
        await GuardarYRefrescarTrackerManualAsync();
    }

    private async Task DeshacerMuerteDesdeUiAsync(uint pid)
    {
        if (_trackerRun is null) return;
        if (!NuzlockeTrackerService.DeshacerMuerte(_trackerRun, pid)) return;
        await GuardarYRefrescarTrackerManualAsync();
    }

    private async Task EliminarRutaFalladaDesdeUiAsync(string id)
    {
        if (_trackerRun is null) return;
        if (!NuzlockeTrackerService.EliminarRutaFallada(_trackerRun, id)) return;
        await GuardarYRefrescarTrackerManualAsync();
    }

    private async Task GuardarYRefrescarTrackerManualAsync()
    {
        if (_trackerRun is null || _trackerRom is null) return;
        TrackerStore.Guardar(_ajustes.DatosDir, _trackerRun);
        RenderizarTracker();
        ActualizarResumenTrackerHero(RomDeLaUltimaPartida());
        if (_firebase is not null && !string.IsNullOrWhiteSpace(_lockeId) && !string.IsNullOrWhiteSpace(_playerTag)
            && string.Equals(_vinculos.LockeDeRom(_trackerRom.RomPath), _lockeId, StringComparison.Ordinal))
        {
            try { await _firebase.GuardarTrackerSummaryAsync(_lockeId, _playerTag, _trackerRun.Resumen()); }
            catch { }
        }
    }

    private TextBlock CrearTextoVacio(string texto) => new()
    {
        Text = texto,
        FontSize = 12.5,
        Foreground = (Brush)FindResource("ColorTextoSuave"),
        Margin = new Thickness(4, 8, 4, 8),
        TextWrapping = TextWrapping.Wrap,
    };

    // ─────────────────────────── eventos UI del Tracker ───────────────────────────

    private async void CmbTrackerRom_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_actualizandoCombosTracker) return;
        if (CmbTrackerRom.SelectedItem is not ComboBoxItem item || item.Tag is not RomEntry rom) return;
        _trackerRom = rom;
        _mapaNodoSeleccionadoId = null;
        _mapaCategoriaEspecial = null;
        _mapaRegionActual = null;
        await CargarTrackerDeRomActualAsync(sincronizarSiVacio: true);
    }

    private async void CmbTrackerCajaRip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_actualizandoCombosTracker || _trackerRun is null || _trackerRom is null) return;
        if (CmbTrackerCajaRip.SelectedItem is not ComboBoxItem item || item.Tag is not int caja) return;
        _trackerRun.CajaCementerio = caja;
        TrackerStore.Guardar(_ajustes.DatosDir, _trackerRun);
        var save = ResolverSavePath(_trackerRom);
        if (save is not null && File.Exists(save))
            await SincronizarTrackerSaveAsync(save, _trackerRom);
    }

    private async void BtnTrackerSincronizar_Click(object sender, RoutedEventArgs e)
    {
        if (_trackerRom is null)
        {
            Aviso("Selecciona una ROM primero.");
            return;
        }
        var save = ResolverSavePath(_trackerRom);
        if (save is null || !File.Exists(save))
        {
            Aviso("Esta ROM todavía no tiene partida guardada (.sav).");
            return;
        }
        await SincronizarTrackerSaveAsync(save, _trackerRom);
        _trackerRun = TrackerStore.Cargar(_ajustes.DatosDir, _trackerRom.RomPath);
        PoblarComboCajaCementerio();
        RenderizarTracker();
        Estado("Tracker sincronizado con el .sav", "#4CAF50");
    }

    private async void BtnTrackerRutaFallada_Click(object sender, RoutedEventArgs e)
    {
        if (_trackerRun is null || _trackerRom is null)
        {
            Aviso("Selecciona una ROM primero.");
            return;
        }
        var ruta = DialogoMote("Nombre de la ruta fallada / saltada (ej. Ruta 3):", "Ruta o zona:");
        if (string.IsNullOrWhiteSpace(ruta)) return;
        NuzlockeTrackerService.RegistrarRutaFallada(_trackerRun, ruta);
        await GuardarYRefrescarTrackerManualAsync();
    }

    private void BtnTrkTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        PanelTrkRutas.Visibility = ReferenceEquals(btn, BtnTrkTabRutas) ? Visibility.Visible : Visibility.Collapsed;
        PanelTrkMapa.Visibility = ReferenceEquals(btn, BtnTrkTabMapa) ? Visibility.Visible : Visibility.Collapsed;
        PanelTrkCementerio.Visibility = ReferenceEquals(btn, BtnTrkTabCementerio) ? Visibility.Visible : Visibility.Collapsed;

        var acento = (Style)FindResource("BotonAcento");
        var normal = (Style)FindResource(typeof(Button));
        foreach (var b in new[] { BtnTrkTabRutas, BtnTrkTabMapa, BtnTrkTabCementerio })
            b.Style = ReferenceEquals(b, btn) ? acento : normal;

        if (ReferenceEquals(btn, BtnTrkTabMapa))
        {
            RenderizarMapaRegion();
            Dispatcher.BeginInvoke(() =>
            {
                if (_mapaZonaEnfoque is not null && _mapaRegionActual?.ZonasEnfoque is { Count: > 0 } zonas)
                {
                    var z = zonas.FirstOrDefault(x => string.Equals(x.Nombre, _mapaZonaEnfoque, StringComparison.Ordinal));
                    if (z is not null) { EnfocarZonaMapa(z); return; }
                }
                if (Math.Abs(_mapaZoomRelativo - 1.0) < 0.01)
                    AplicarTransformacionMapa();
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private Button CrearBotonZonaMapa(string texto, bool activo) => new()
    {
        Content = texto,
        Padding = new Thickness(10, 4, 10, 4),
        Margin = new Thickness(0, 0, 6, 4),
        FontSize = 11.5,
        Style = (Style)FindResource(activo ? "BotonAcento" : typeof(Button)),
    };

    private double CalcularEscalaBaseMapa(RegionMapa region)
    {
        var vw = MarcoTrkMapa.ActualWidth > 40 ? MarcoTrkMapa.ActualWidth : 740;
        var vh = MarcoTrkMapa.ActualHeight > 40 ? MarcoTrkMapa.ActualHeight : 540;
        return Math.Min(vw / region.AnchoCanvas, vh / region.AltoCanvas);
    }

    private void AplicarTransformacionMapa(double? txDeseado = null, double? tyDeseado = null)
    {
        if (_mapaRegionActual is null) return;
        var region = _mapaRegionActual;
        var vw = MarcoTrkMapa.ActualWidth > 40 ? MarcoTrkMapa.ActualWidth : 740;
        var vh = MarcoTrkMapa.ActualHeight > 40 ? MarcoTrkMapa.ActualHeight : 540;

        _mapaZoomRelativo = Math.Clamp(_mapaZoomRelativo, 1.0, 5.5);
        var escalaTotal = CalcularEscalaBaseMapa(region) * _mapaZoomRelativo;
        MapaScaleTransform.ScaleX = escalaTotal;
        MapaScaleTransform.ScaleY = escalaTotal;

        var mw = region.AnchoCanvas * escalaTotal;
        var mh = region.AltoCanvas * escalaTotal;

        var tx = txDeseado ?? (vw - mw) / 2;
        var ty = tyDeseado ?? (vh - mh) / 2;

        tx = mw <= vw ? (vw - mw) / 2 : Math.Clamp(tx, vw - mw, 0);
        ty = mh <= vh ? (vh - mh) / 2 : Math.Clamp(ty, vh - mh, 0);

        MapaTranslateTransform.X = tx;
        MapaTranslateTransform.Y = ty;
        TxtTrkMapaZoom.Text = $"{Math.Round(_mapaZoomRelativo * 100)}%";

        // Compensar parcialmente el tamaño de pines/etiquetas al ampliar para mantener nitidez
        var inv = 1.0 / Math.Pow(_mapaZoomRelativo, 0.65);
        foreach (var el in _mapaPinesCompensados)
            el.RenderTransform = new ScaleTransform(inv, inv);

        var mostrarEtiquetasExtra = _mapaZoomRelativo >= 1.65;
        foreach (var lbl in _mapaEtiquetasZoom)
            lbl.Visibility = mostrarEtiquetasExtra ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EnfocarZonaMapa(ZonaEnfoqueMapa? zona)
    {
        if (_mapaRegionRaiz is null) return;
        var raiz = _mapaRegionRaiz;
        var vw = MarcoTrkMapa.ActualWidth > 40 ? MarcoTrkMapa.ActualWidth : 740;
        var vh = MarcoTrkMapa.ActualHeight > 40 ? MarcoTrkMapa.ActualHeight : 540;

        if (zona is null)
        {
            _mapaRegionActual = raiz;
            _mapaZonaEnfoque = null;
            _mapaZoomRelativo = 1.0;
            _mapaNodoSeleccionadoId = null;
            RenderizarMapaRegion();
            AplicarTransformacionMapa();
            return;
        }

        // Si la zona tiene su propio mapa dedicado (como las 4 islas de Alola), cambiar al mapa de la isla
        if (zona.SubMapa is not null)
        {
            _mapaRegionActual = zona.SubMapa;
            _mapaZonaEnfoque = zona.Nombre;
            _mapaZoomRelativo = 1.0;
            _mapaCategoriaEspecial = null;
            _mapaNodoSeleccionadoId = null;
            RenderizarMapaRegion();
            AplicarTransformacionMapa();
            return;
        }

        _mapaRegionActual = raiz;
        _mapaZonaEnfoque = zona.Nombre;
        var baseScale = CalcularEscalaBaseMapa(raiz);
        var zw = Math.Max(40, (zona.UMax - zona.UMin) * raiz.AnchoCanvas);
        var zh = Math.Max(40, (zona.VMax - zona.VMin) * raiz.AltoCanvas);
        var targetScale = Math.Min(vw / zw, vh / zh) * 0.90;
        _mapaZoomRelativo = Math.Clamp(targetScale / baseScale, 1.0, 5.5);

        var escalaTotal = baseScale * _mapaZoomRelativo;
        var cx = (zona.UMin + zona.UMax) / 2 * raiz.AnchoCanvas;
        var cy = (zona.VMin + zona.VMax) / 2 * raiz.AltoCanvas;
        var tx = vw / 2 - cx * escalaTotal;
        var ty = vh / 2 - cy * escalaTotal;

        RenderizarMapaRegion();
        AplicarTransformacionMapa(tx, ty);
    }

    private void ZoomMapaAlrededor(double factor, Point puntoEnMarco)
    {
        if (_mapaRegionActual is null) return;
        var region = _mapaRegionActual;
        var baseScale = CalcularEscalaBaseMapa(region);
        var escalaAnterior = baseScale * _mapaZoomRelativo;

        var nuevoZoom = Math.Clamp(_mapaZoomRelativo * factor, 1.0, 5.5);
        if (Math.Abs(nuevoZoom - _mapaZoomRelativo) < 0.005) return;

        var cx = (puntoEnMarco.X - MapaTranslateTransform.X) / escalaAnterior;
        var cy = (puntoEnMarco.Y - MapaTranslateTransform.Y) / escalaAnterior;

        _mapaZoomRelativo = nuevoZoom;
        var nuevaEscala = baseScale * _mapaZoomRelativo;
        var tx = puntoEnMarco.X - cx * nuevaEscala;
        var ty = puntoEnMarco.Y - cy * nuevaEscala;
        AplicarTransformacionMapa(tx, ty);
    }

    private void BtnTrkMapaZoomIn_Click(object sender, RoutedEventArgs e)
    {
        var centro = new Point(MarcoTrkMapa.ActualWidth / 2, MarcoTrkMapa.ActualHeight / 2);
        ZoomMapaAlrededor(1.35, centro);
    }

    private void BtnTrkMapaZoomOut_Click(object sender, RoutedEventArgs e)
    {
        var centro = new Point(MarcoTrkMapa.ActualWidth / 2, MarcoTrkMapa.ActualHeight / 2);
        ZoomMapaAlrededor(1.0 / 1.35, centro);
    }

    private void BtnTrkMapaReset_Click(object sender, RoutedEventArgs e) => EnfocarZonaMapa(null);

    private void MarcoTrkMapa_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_mapaRegionActual is null) return;
        e.Handled = true;
        ZoomMapaAlrededor(e.Delta > 0 ? 1.22 : 1.0 / 1.22, e.GetPosition(MarcoTrkMapa));
    }

    private void MarcoTrkMapa_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_mapaRegionActual is null) return;
        _mapaArrastrando = true;
        _mapaMovioEnArrastre = false;
        _mapaInicioArrastre = e.GetPosition(MarcoTrkMapa);
        _mapaInicioTx = MapaTranslateTransform.X;
        _mapaInicioTy = MapaTranslateTransform.Y;
        MarcoTrkMapa.CaptureMouse();
    }

    private void MarcoTrkMapa_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_mapaArrastrando) return;
        var pos = e.GetPosition(MarcoTrkMapa);
        var dx = pos.X - _mapaInicioArrastre.X;
        var dy = pos.Y - _mapaInicioArrastre.Y;
        if (Math.Abs(dx) > 4 || Math.Abs(dy) > 4)
            _mapaMovioEnArrastre = true;
        if (_mapaMovioEnArrastre)
            AplicarTransformacionMapa(_mapaInicioTx + dx, _mapaInicioTy + dy);
    }

    private void MarcoTrkMapa_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_mapaArrastrando) return;
        _mapaArrastrando = false;
        if (MarcoTrkMapa.IsMouseCaptured)
            MarcoTrkMapa.ReleaseMouseCapture();

        // Si fue un clic limpio sobre una isla/zona en vista general, acercar a esa isla
        if (!_mapaMovioEnArrastre && _mapaZoomRelativo < 1.35 && _mapaRegionActual?.ZonasEnfoque is { Count: > 0 } zonas)
        {
            var pos = e.GetPosition(MarcoTrkMapa);
            var escala = CalcularEscalaBaseMapa(_mapaRegionActual) * _mapaZoomRelativo;
            var u = (pos.X - MapaTranslateTransform.X) / (escala * _mapaRegionActual.AnchoCanvas);
            var v = (pos.Y - MapaTranslateTransform.Y) / (escala * _mapaRegionActual.AltoCanvas);
            var isla = zonas.FirstOrDefault(z => u >= z.UMin && u <= z.UMax && v >= z.VMin && v <= z.VMax);
            if (isla is not null)
                EnfocarZonaMapa(isla);
        }
    }

    private void MarcoTrkMapa_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_mapaRegionActual is not null && PanelTrkMapa.Visibility == Visibility.Visible && Math.Abs(_mapaZoomRelativo - 1.0) < 0.01)
            AplicarTransformacionMapa();
    }
}
