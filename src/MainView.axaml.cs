using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SpaceTraffic.Data;
using SpaceTraffic.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace SpaceTraffic;

public partial class MainView : UserControl
{
    public Scenar? CurrentScenario { get; private set; }

    // Časování simulace a vykreslování
    private readonly DispatcherTimer _renderTimer;
    private readonly Stopwatch _stopwatch = new();
    private double _lastElapsedSeconds = 0.0;
    private bool _isPaused = false;
    private double _simSpeedMultiplier = 1.0;

    private readonly DateTime _startDate = new(2026, 9, 21);
    private int _completedSimDays = 0;
    private double _totalSimDays = 0.0;
    private readonly Random _random = new();

    // Maximální poloměr soustavy pro přepočet měřítka
    private double _maxSystemRadius = 1.0;

    // Parametry přiblížení (Zoom) a posunu (Pan) mapy
    private double _zoomFactor = 1.0;
    private double _panOffsetX = 0.0;
    private double _panOffsetY = 0.0;
    private bool _isPanning = false;
    private Point _lastPanMousePos;

    // Vybrané objekty
    private VesmirneTeleso? _selectedBody;
    private Lod? _selectedShip;

    // Mřížka a bitmapa pro heat-mapu dopravy
    private const int GridResolution = 64;
    private readonly int[,] _trafficGrid = new int[GridResolution, GridResolution];
    private int _maxTrafficCount = 1;
    private bool _isHeatmapVisible = true;
    private bool _heatmapDirty = true;
    private WriteableBitmap? _heatmapBitmap;
    private Image? _heatmapImage;

    // Vizuální prvky trajektorie vybrané lodi
    private Polyline? _selectedShipPastPath;
    private Line? _selectedShipPlannedLine;
    private TextBlock? _selectedShipEtaLabel;

    private class TelesoVisual
    {
        public Ellipse? OrbitLine { get; set; }
        public Ellipse SelectionRing { get; set; } = new();
        public Ellipse BodyShape { get; set; } = new();
        public TextBlock Label { get; set; } = new();
        public Rectangle WarehouseBg { get; set; } = new();
        public Rectangle WarehouseFg { get; set; } = new();
        public TextBlock WarehouseText { get; set; } = new();
    }

    private class LodVisual
    {
        public Ellipse SelectionRing { get; set; } = new();
        public Canvas EngineFlameGroup { get; set; } = new();
        public ScaleTransform FlameScale { get; set; } = new(1, 1);
        public Canvas ShipContainer { get; set; } = new();
        public RotateTransform Rotation { get; set; } = new(0);
        public TextBlock Label { get; set; } = new();
        public TextBlock StatusArrow { get; set; } = new();
    }

    private readonly Dictionary<VesmirneTeleso, TelesoVisual> _bodyVisuals = new();
    private readonly Dictionary<Lod, LodVisual> _shipVisuals = new();

    // Inicializuje komponenty, vykreslovací časovač a načte výchozí scénář
    public MainView()
    {
        InitializeComponent();

        _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _renderTimer.Tick += RenderTimer_Tick;

        this.AttachedToVisualTree += (_, _) => this.Focus();

        if (CurrentScenario == null)
        {
            NactiScenar(Program.ScenarioName);
        }
    }

    // Vypočítá Eukleidovskou vzdálenost ze složek vektoru
    private static double Vzdalenost(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

    // Načte scénář, resetuje stav simulace a vytvoří prvky scény
    public void NactiScenar(string scenarioName)
    {
        try
        {
            string filePath = System.IO.Path.Combine("data", scenarioName);
            CurrentScenario = NacteniScn.Load(filePath);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Chyba načítání scénáře: {ex.Message}");
            return;
        }

        _completedSimDays = 0;
        _totalSimDays = 0.0;
        _lastElapsedSeconds = 0.0;
        _selectedBody = null;
        _selectedShip = null;
        _zoomFactor = 1.0;
        _panOffsetX = 0.0;
        _panOffsetY = 0.0;
        AktualizujZoomText();

        Array.Clear(_trafficGrid, 0, _trafficGrid.Length);
        _maxTrafficCount = 1;
        _heatmapDirty = true;

        foreach (var body in CurrentScenario.Bodies)
        {
            body.MaxObservedWarehouse = Math.Max(body.Warehouse, body.ProdMax * 10);
            if (body.MaxObservedWarehouse <= 0) body.MaxObservedWarehouse = 100;
            body.WarehouseHistory.Clear();
            body.WarehouseHistory.Add((0, body.Warehouse));
        }

        SpoctiMaxPolomerSystemu();
        InicializujLode();
        VytvorPrvkySceny();

        // Výchozí výběr prvního tělesa s produkcí pro okamžité zobrazení grafu
        var prvniTeleso = CurrentScenario.Bodies.FirstOrDefault(b => b.ProdMax > 0) ?? CurrentScenario.Bodies.FirstOrDefault();
        if (prvniTeleso != null)
        {
            VyberTeleso(prvniTeleso);
        }

        SimulationTimeText.Text = _startDate.ToString("dd. MM. yyyy");

        _stopwatch.Restart();
        _renderTimer.Start();
    }

    // Zjistí nejvzdálenější oběžnou dráhu v soustavě pro výpočet měřítka
    private void SpoctiMaxPolomerSystemu()
    {
        if (CurrentScenario == null) return;

        double maxR = 0;
        foreach (var body in CurrentScenario.Bodies)
        {
            double cumR = GetCumulativeOrbitRadius(body);
            if (cumR > maxR) maxR = cumR;
        }

        _maxSystemRadius = maxR > 0 ? maxR : 100.0;
    }

    // Sečte poloměr dráhy tělesa včetně drah jeho mateřských těles
    private double GetCumulativeOrbitRadius(VesmirneTeleso body)
    {
        double r = body.OrbitRadius;
        if (!string.IsNullOrEmpty(body.ParentName) && CurrentScenario != null)
        {
            var parent = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == body.ParentName);
            if (parent != null) r += GetCumulativeOrbitRadius(parent);
        }
        return r;
    }

    // Nastaví počáteční pozici a stav všech lodí na jejich startovních tělesech
    private void InicializujLode()
    {
        if (CurrentScenario == null) return;

        foreach (var lod in CurrentScenario.Ships)
        {
            var startBody = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == lod.StartBodyName);
            if (startBody != null)
            {
                var (x, y) = VypoctiFyzikalniPozici(startBody, 0);
                lod.CurrentX = x;
                lod.CurrentY = y;
            }
            lod.CurrentLoad = 0;
            lod.Stav = LodStav.NAKLADKA;
            lod.TargetBodyName = lod.StartBodyName;
            lod.DobaCekaniDni = 0;
            lod.DirX = 0;
            lod.DirY = -1;
            lod.HeadingAngleDeg = 0;
            lod.CurrentTripPath.Clear();
            lod.LastGridX = -1;
            lod.LastGridY = -1;
        }
    }

    // Vytvoří grafické objekty na plátně (heat-mapu, dráhy, tělesa, trajektorie a lodě)
    private void VytvorPrvkySceny()
    {
        if (CurrentScenario == null) return;

        SpaceCanvas.Children.Clear();
        _bodyVisuals.Clear();
        _shipVisuals.Clear();

        // Vrstva heat-mapy na pozadí
        _heatmapBitmap = new WriteableBitmap(
            new PixelSize(GridResolution, GridResolution),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        _heatmapImage = new Image
        {
            Source = _heatmapBitmap,
            Stretch = Stretch.Fill,
            Opacity = 0.72,
            IsVisible = _isHeatmapVisible,
            IsHitTestVisible = false
        };
        RenderOptions.SetBitmapInterpolationMode(_heatmapImage, BitmapInterpolationMode.MediumQuality);
        SpaceCanvas.Children.Add(_heatmapImage);

        // Prvky trajektorie vybrané lodi
        _selectedShipPastPath = new Polyline
        {
            Stroke = Brush.Parse("#33FF66"),
            StrokeThickness = 2.5,
            IsVisible = false,
            IsHitTestVisible = false
        };
        _selectedShipPlannedLine = new Line
        {
            Stroke = Brush.Parse("#38BDF8"),
            StrokeThickness = 2.0,
            StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 4, 3 },
            IsVisible = false,
            IsHitTestVisible = false
        };
        _selectedShipEtaLabel = new TextBlock
        {
            Foreground = Brush.Parse("#00FFCC"),
            Background = Brush.Parse("#C00A0A1E"),
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            Padding = new Thickness(4, 1),
            IsVisible = false,
            IsHitTestVisible = false
        };

        // Vytvoření prvků vesmírných těles
        foreach (var teleso in CurrentScenario.Bodies)
        {
            var visual = new TelesoVisual();

            if (teleso.OrbitRadius > 0)
            {
                visual.OrbitLine = new Ellipse
                {
                    Stroke = new SolidColorBrush(Color.Parse("#35FFFFFF")),
                    StrokeThickness = 1,
                    StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 2, 3 },
                    IsHitTestVisible = false
                };
                SpaceCanvas.Children.Add(visual.OrbitLine);
            }

            IBrush fillBrush = teleso.Type.ToLowerInvariant() switch
            {
                "star" => Brushes.Gold,
                "planet" => Brushes.DeepSkyBlue,
                "moon" => Brushes.LightGray,
                "asteroid" => Brushes.SandyBrown,
                _ => Brushes.White
            };

            double drawSize = Math.Clamp(teleso.Size * 12.0, 8.0, 34.0);

            visual.SelectionRing = new Ellipse
            {
                Width = drawSize + 10,
                Height = drawSize + 10,
                Stroke = Brush.Parse("#00FFCC"),
                StrokeThickness = 2,
                IsVisible = false,
                IsHitTestVisible = false
            };
            SpaceCanvas.Children.Add(visual.SelectionRing);

            visual.BodyShape = new Ellipse
            {
                Width = drawSize,
                Height = drawSize,
                Fill = fillBrush,
                Stroke = new SolidColorBrush(Color.Parse("#60FFFFFF")),
                StrokeThickness = 1,
                IsHitTestVisible = false
            };
            SpaceCanvas.Children.Add(visual.BodyShape);

            visual.Label = new TextBlock
            {
                Text = teleso.Name,
                Foreground = Brushes.White,
                FontSize = 11,
                FontWeight = FontWeight.Bold,
                IsHitTestVisible = false
            };
            SpaceCanvas.Children.Add(visual.Label);

            visual.WarehouseBg = new Rectangle
            {
                Width = 36,
                Height = 4,
                Fill = new SolidColorBrush(Color.Parse("#60808080")),
                RadiusX = 2,
                RadiusY = 2,
                IsHitTestVisible = false
            };
            visual.WarehouseFg = new Rectangle
            {
                Width = 0,
                Height = 4,
                Fill = Brushes.LimeGreen,
                RadiusX = 2,
                RadiusY = 2,
                IsHitTestVisible = false
            };
            visual.WarehouseText = new TextBlock
            {
                Text = $"{teleso.Warehouse}",
                Foreground = Brushes.LightGreen,
                FontSize = 10,
                IsHitTestVisible = false
            };

            SpaceCanvas.Children.Add(visual.WarehouseBg);
            SpaceCanvas.Children.Add(visual.WarehouseFg);
            SpaceCanvas.Children.Add(visual.WarehouseText);

            _bodyVisuals.Add(teleso, visual);
        }

        SpaceCanvas.Children.Add(_selectedShipPastPath);
        SpaceCanvas.Children.Add(_selectedShipPlannedLine);
        SpaceCanvas.Children.Add(_selectedShipEtaLabel);

        // Vytvoření vícevrstvých vektorových transportních lodí podle parametrů Speed a Capacity
        foreach (var lod in CurrentScenario.Ships)
        {
            var visual = new LodVisual();
            visual.Rotation = new RotateTransform(0);
            visual.FlameScale = new ScaleTransform(1.0, 1.0);

            visual.SelectionRing = new Ellipse
            {
                Width = 36,
                Height = 36,
                Stroke = Brush.Parse("#33FF66"),
                StrokeThickness = 2,
                IsVisible = false,
                IsHitTestVisible = false
            };
            SpaceCanvas.Children.Add(visual.SelectionRing);

            // Skupina plamenů trysek (rotuje i se natahuje kolem (0, 0))
            var flameTransform = new TransformGroup();
            flameTransform.Children.Add(visual.FlameScale);
            flameTransform.Children.Add(visual.Rotation);

            visual.EngineFlameGroup = new Canvas
            {
                RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute),
                RenderTransform = flameTransform,
                IsVisible = false,
                IsHitTestVisible = false
            };
            SpaceCanvas.Children.Add(visual.EngineFlameGroup);

            // Skupina prvků trupu lodi (rotuje přesně kolem (0, 0))
            visual.ShipContainer = new Canvas
            {
                RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute),
                RenderTransform = visual.Rotation,
                IsHitTestVisible = false
            };
            SpaceCanvas.Children.Add(visual.ShipContainer);

            IBrush labelColor = SestavModelLodi(lod, visual.ShipContainer, visual.EngineFlameGroup);

            visual.Label = new TextBlock
            {
                Text = $"{lod.Name} (0/{lod.Capacity})",
                Foreground = labelColor,
                FontSize = 10,
                FontWeight = FontWeight.SemiBold,
                IsHitTestVisible = false
            };
            visual.StatusArrow = new TextBlock
            {
                Text = "",
                Foreground = Brushes.Yellow,
                FontSize = 13,
                FontWeight = FontWeight.Bold,
                IsHitTestVisible = false
            };

            SpaceCanvas.Children.Add(visual.Label);
            SpaceCanvas.Children.Add(visual.StatusArrow);

            _shipVisuals.Add(lod, visual);
        }
    }

    // Sestaví vícevrstvý vektorový model lodi (trup, křídla, kontejnery, kokpit, trysky) podle Speed a Capacity
    private static IBrush SestavModelLodi(Lod lod, Canvas hullCanvas, Canvas flameCanvas)
    {
        // Pomocná lokální funkce pro přidání plamene k jedné trysce
        void PridejPlamen(double offsetX, double offsetY, double width, double length, string innerColor, string outerColor)
        {
            flameCanvas.Children.Add(new Polygon
            {
                Points = new List<Point>
                {
                    new(offsetX - width / 2.0, offsetY),
                    new(offsetX + width / 2.0, offsetY),
                    new(offsetX, offsetY + length)
                },
                Fill = Brush.Parse(innerColor),
                Stroke = Brush.Parse(outerColor),
                StrokeThickness = 0.8
            });
        }

        // 1. TĚŽKÝ NÁKLADNÍ TANKER (Capacity >= 80): zlatý tahač se 6 nákladovými moduly a 3 tryskami
        if (lod.Capacity >= 80)
        {
            // Zadní nosný rám a 3 trysky
            hullCanvas.Children.Add(new Rectangle
            {
                Width = 18,
                Height = 14,
                Fill = Brush.Parse("#475569"),
                Stroke = Brush.Parse("#94A3B8"),
                StrokeThickness = 0.8,
                [Canvas.LeftProperty] = -9.0,
                [Canvas.TopProperty] = -4.0
            });

            // 6 bočních nákladových kontejnerů (3 vlevo, 3 vpravo)
            double[] kontejnerY = { -4.5, 0.5, 5.5 };
            foreach (double ky in kontejnerY)
            {
                hullCanvas.Children.Add(new Rectangle
                {
                    Width = 5.5,
                    Height = 4.0,
                    RadiusX = 1,
                    RadiusY = 1,
                    Fill = Brush.Parse("#F59E0B"),
                    Stroke = Brush.Parse("#FEF08A"),
                    StrokeThickness = 0.6,
                    [Canvas.LeftProperty] = -11.5,
                    [Canvas.TopProperty] = ky
                });
                hullCanvas.Children.Add(new Rectangle
                {
                    Width = 5.5,
                    Height = 4.0,
                    RadiusX = 1,
                    RadiusY = 1,
                    Fill = Brush.Parse("#F59E0B"),
                    Stroke = Brush.Parse("#FEF08A"),
                    StrokeThickness = 0.6,
                    [Canvas.LeftProperty] = 6.0,
                    [Canvas.TopProperty] = ky
                });
            }

            // Centrální páteř a pancéřovaná příď
            hullCanvas.Children.Add(new Polygon
            {
                Points = new List<Point>
                {
                    new(-3.5, -14), new(3.5, -14), new(5.5, -7),
                    new(4.5, 11), new(-4.5, 11), new(-5.5, -7)
                },
                Fill = Brush.Parse("#D97706"),
                Stroke = Brushes.White,
                StrokeThickness = 0.9
            });

            // Kokpit můstku
            hullCanvas.Children.Add(new Polygon
            {
                Points = new List<Point>
                {
                    new(-2.2, -12), new(2.2, -12), new(3.0, -8.5), new(-3.0, -8.5)
                },
                Fill = Brush.Parse("#0F172A"),
                Stroke = Brush.Parse("#38BDF8"),
                StrokeThickness = 0.6
            });

            PridejPlamen(-5.5, 10.5, 3.6, 12, "#FEF08A", "#EA580C");
            PridejPlamen(0.0, 11.5, 4.4, 15, "#FEF08A", "#EA580C");
            PridejPlamen(5.5, 10.5, 3.6, 12, "#FEF08A", "#EA580C");

            return Brush.Parse("#FBBF24");
        }

        // 2. LEHKÝ RYCHLÝ KURÝR (Speed >= 0.4 nebo Capacity <= 25): šípovitý azurový stíhač s kachními křídly
        if (lod.Speed >= 0.4 || lod.Capacity <= 25)
        {
            // Hlavní šípovitá křídla s červenými pozičními konci
            hullCanvas.Children.Add(new Polygon
            {
                Points = new List<Point>
                {
                    new(0, -6), new(-12, 6), new(-12, 9), new(-4, 6),
                    new(4, 6), new(12, 9), new(12, 6)
                },
                Fill = Brush.Parse("#0284C7"),
                Stroke = Brush.Parse("#7DD3FC"),
                StrokeThickness = 0.8
            });

            // Přední stabilizátory a zadní ocasní plochy
            hullCanvas.Children.Add(new Polygon
            {
                Points = new List<Point>
                {
                    new(0, -10), new(-5.5, -3), new(-4, -1.5),
                    new(4, -1.5), new(5.5, -3)
                },
                Fill = Brush.Parse("#38BDF8"),
                Stroke = Brushes.White,
                StrokeThickness = 0.7
            });

            // Štíhlý centrální trup
            hullCanvas.Children.Add(new Polygon
            {
                Points = new List<Point>
                {
                    new(0, -14), new(-3.2, -3), new(-3.5, 8),
                    new(-1.5, 9.5), new(1.5, 9.5), new(3.5, 8), new(3.2, -3)
                },
                Fill = Brush.Parse("#38BDF8"),
                Stroke = Brushes.White,
                StrokeThickness = 0.9
            });

            // Prosklený kapkovitý kokpit
            hullCanvas.Children.Add(new Ellipse
            {
                Width = 3.6,
                Height = 7.5,
                Fill = Brush.Parse("#082F49"),
                Stroke = Brush.Parse("#BAE6FD"),
                StrokeThickness = 0.7,
                [Canvas.LeftProperty] = -1.8,
                [Canvas.TopProperty] = -8.5
            });

            PridejPlamen(-2.2, 9.0, 3.0, 14, "#E0F2FE", "#0284C7");
            PridejPlamen(2.2, 9.0, 3.0, 14, "#E0F2FE", "#0284C7");

            return Brush.Parse("#38BDF8");
        }

        // 3. STŘEDNÍ UNIVERZÁLNÍ TRANSPORTÉR: oranžovo-bílý raketoplán s bočními moduly
        // Deltoidní křídla
        hullCanvas.Children.Add(new Polygon
        {
            Points = new List<Point>
            {
                new(0, -4), new(-11.5, 6.5), new(-11.5, 9), new(-4.5, 7.5),
                new(4.5, 7.5), new(11.5, 9), new(11.5, 6.5)
            },
            Fill = Brush.Parse("#EA580C"),
            Stroke = Brush.Parse("#FED7AA"),
            StrokeThickness = 0.8
        });

        // Boční válcové nákladové moduly (2 vlevo, 2 vpravo)
        foreach (double my in new[] { -1.5, 2.5 })
        {
            hullCanvas.Children.Add(new Rectangle
            {
                Width = 3.5,
                Height = 3.2,
                Fill = Brush.Parse("#C2410C"),
                Stroke = Brush.Parse("#FFEDD5"),
                StrokeThickness = 0.5,
                [Canvas.LeftProperty] = -7.2,
                [Canvas.TopProperty] = my
            });
            hullCanvas.Children.Add(new Rectangle
            {
                Width = 3.5,
                Height = 3.2,
                Fill = Brush.Parse("#C2410C"),
                Stroke = Brush.Parse("#FFEDD5"),
                StrokeThickness = 0.5,
                [Canvas.LeftProperty] = 3.7,
                [Canvas.TopProperty] = my
            });
        }

        // Hlavní trup raketoplánu
        hullCanvas.Children.Add(new Polygon
        {
            Points = new List<Point>
            {
                new(0, -13), new(-3.8, -5), new(-4.5, 8.5),
                new(4.5, 8.5), new(3.8, -5)
            },
            Fill = Brush.Parse("#FB923C"),
            Stroke = Brushes.White,
            StrokeThickness = 0.9
        });

        // Bílý pruh na trupu a tmavý kokpit
        hullCanvas.Children.Add(new Polygon
        {
            Points = new List<Point>
            {
                new(0, -11.5), new(-2.2, -5.5), new(2.2, -5.5)
            },
            Fill = Brushes.White
        });
        hullCanvas.Children.Add(new Ellipse
        {
            Width = 4.0,
            Height = 5.5,
            Fill = Brush.Parse("#1E293B"),
            Stroke = Brush.Parse("#FED7AA"),
            StrokeThickness = 0.6,
            [Canvas.LeftProperty] = -2.0,
            [Canvas.TopProperty] = -8.5
        });

        PridejPlamen(-2.5, 8.5, 3.4, 13, "#FEF08A", "#EA580C");
        PridejPlamen(2.5, 8.5, 3.4, 13, "#FEF08A", "#EA580C");

        return Brush.Parse("#FB923C");
    }

    // Přepíná viditelnost heat-mapy při stisku klávesy 'M'
    private void MainView_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.M)
        {
            _isHeatmapVisible = !_isHeatmapVisible;
            HeatmapCheckBox.IsChecked = _isHeatmapVisible;
            if (_heatmapImage != null)
            {
                _heatmapImage.IsVisible = _isHeatmapVisible;
            }
            e.Handled = true;
        }
    }

    // Reaguje na zaškrtnutí/odškrtnutí zobrazení heat-mapy v panelu
    private void HeatmapCheckBox_Changed(object? sender, RoutedEventArgs e)
    {
        _isHeatmapVisible = HeatmapCheckBox.IsChecked == true;
        if (_heatmapImage != null)
        {
            _heatmapImage.IsVisible = _isHeatmapVisible;
        }
    }

    // Pozastaví nebo obnoví běh simulace
    private void PauseButton_Click(object? sender, RoutedEventArgs e)
    {
        _isPaused = !_isPaused;
        PauseButton.Content = _isPaused ? "▶ Pokračovat" : "⏸ Pauza";
        AktualizujStatusText();
    }

    // Mění rychlost simulace podle hodnoty posuvníku
    private void SpeedSlider_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        _simSpeedMultiplier = Math.Round(e.NewValue, 2);
        if (SpeedValueText != null)
        {
            SpeedValueText.Text = $"{_simSpeedMultiplier:0.0}x";
        }
        AktualizujStatusText();
    }

    // Nastaví předvolenou rychlost po kliknutí na tlačítko (0.5x až 10x)
    private void SpeedPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag != null &&
            double.TryParse(btn.Tag.ToString(), CultureInfo.InvariantCulture, out double preset))
        {
            _isPaused = false;
            PauseButton.Content = "⏸ Pauza";
            SpeedSlider.Value = preset;
        }
    }

    // Zruší výběr transportní lodi
    private void ClearShipSelection_Click(object? sender, RoutedEventArgs e)
    {
        VyberLod(null);
    }

    // Přiblíží mapu po kliknutí na tlačítko '+'
    private void ZoomInButton_Click(object? sender, RoutedEventArgs e)
    {
        NastavZoom(_zoomFactor * 1.25);
    }

    // Oddálí mapu po kliknutí na tlačítko '-'
    private void ZoomOutButton_Click(object? sender, RoutedEventArgs e)
    {
        NastavZoom(_zoomFactor / 1.25);
    }

    // Obnoví výchozí přiblížení (100 %) a vycentrování mapy
    private void ResetViewButton_Click(object? sender, RoutedEventArgs e)
    {
        _zoomFactor = 1.0;
        _panOffsetX = 0.0;
        _panOffsetY = 0.0;
        AktualizujZoomText();
    }

    // Změní úroveň přiblížení v povoleném intervalu a aktualizuje ukazatel
    private void NastavZoom(double novyZoom)
    {
        _zoomFactor = Math.Clamp(novyZoom, 0.4, 5.0);
        AktualizujZoomText();
    }

    private void AktualizujZoomText()
    {
        if (ZoomLevelText != null)
        {
            ZoomLevelText.Text = $"{Math.Round(_zoomFactor * 100)}%";
        }
    }

    // Přibližuje nebo oddaluje mapu kolečkem myši kolem pozice kurzoru
    private void SpaceCanvas_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        double oldZoom = _zoomFactor;
        double factor = e.Delta.Y > 0 ? 1.15 : (1.0 / 1.15);
        double newZoom = Math.Clamp(oldZoom * factor, 0.4, 5.0);

        if (Math.Abs(newZoom - oldZoom) > 0.0001)
        {
            var mousePos = e.GetPosition(SpaceCanvas);
            double canvasW = SpaceCanvas.Bounds.Width > 0 ? SpaceCanvas.Bounds.Width : 800;
            double canvasH = SpaceCanvas.Bounds.Height > 0 ? SpaceCanvas.Bounds.Height : 600;
            double centerX = canvasW / 2.0;
            double centerY = canvasH / 2.0;

            double ratio = newZoom / oldZoom;
            _panOffsetX = (mousePos.X - centerX) - ((mousePos.X - centerX - _panOffsetX) * ratio);
            _panOffsetY = (mousePos.Y - centerY) - ((mousePos.Y - centerY - _panOffsetY) * ratio);

            _zoomFactor = newZoom;
            AktualizujZoomText();
        }
        e.Handled = true;
    }

    // Posouvá zvětšenou mapu při tažení myší se stisknutým pravým tlačítkem
    private void SpaceCanvas_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_isPanning)
        {
            var currentPos = e.GetPosition(SpaceCanvas);
            _panOffsetX += currentPos.X - _lastPanMousePos.X;
            _panOffsetY += currentPos.Y - _lastPanMousePos.Y;
            _lastPanMousePos = currentPos;
        }
    }

    // Ukončí režim posunu mapy po uvolnění pravého tlačítka myši
    private void SpaceCanvas_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_isPanning)
        {
            _isPanning = false;
            e.Pointer.Capture(null);
        }
    }

    // Exportuje zjednodušenou (bez barevné heat-mapy) vizualizaci aktuálního stavu do vektorového SVG souboru
    private void ExportSvgButton_Click(object? sender, RoutedEventArgs e)
    {
        if (CurrentScenario == null) return;

        try
        {
            double width = 1000;
            double height = 1000;
            double margin = 80;
            double scale = (width - 2 * margin) / (2 * _maxSystemRadius);
            if (scale <= 0) scale = 1.0;
            double cx = width / 2.0;
            double cy = height / 2.0;

            string Fmt(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
            string EscapeXml(string s) => s.Replace("&", "&").Replace("<", "<").Replace(">", ">");

            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{Fmt(width)}\" height=\"{Fmt(height)}\" viewBox=\"0 0 {Fmt(width)} {Fmt(height)}\">");
            sb.AppendLine($"  <rect width=\"100%\" height=\"100%\" fill=\"#0A0A1E\" />");

            // Hlavička se simulačním datem a názvem scénáře
            DateTime currentSimDate = _startDate.AddDays(_completedSimDays);
            sb.AppendLine($"  <text x=\"24\" y=\"36\" fill=\"#FFFFFF\" font-family=\"sans-serif\" font-size=\"20\" font-weight=\"bold\">SpaceTraffic – {EscapeXml(Program.ScenarioName)}</text>");
            sb.AppendLine($"  <text x=\"24\" y=\"60\" fill=\"#00FFCC\" font-family=\"sans-serif\" font-size=\"14\">Simulační datum: {currentSimDate:dd. MM. yyyy}</text>");

            // 1. Oběžné dráhy
            foreach (var body in CurrentScenario.Bodies)
            {
                if (body.OrbitRadius <= 0 || string.IsNullOrEmpty(body.ParentName)) continue;
                var parent = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == body.ParentName);
                if (parent == null) continue;

                var (pX, pY) = VypoctiFyzikalniPozici(parent, _totalSimDays);
                double sx = cx + pX * scale;
                double sy = cy + pY * scale;
                double r = body.OrbitRadius * scale;

                sb.AppendLine($"  <circle cx=\"{Fmt(sx)}\" cy=\"{Fmt(sy)}\" r=\"{Fmt(r)}\" fill=\"none\" stroke=\"#445577\" stroke-width=\"1\" stroke-dasharray=\"4,4\" />");
            }

            // 2. Vesmírná tělesa a stav jejich skladů
            foreach (var body in CurrentScenario.Bodies)
            {
                var (physX, physY) = VypoctiFyzikalniPozici(body, _totalSimDays);
                double sx = cx + physX * scale;
                double sy = cy + physY * scale;
                double r = Math.Clamp(body.Size * 6.0, 4.0, 17.0);

                string fill = body.Type.ToLowerInvariant() switch
                {
                    "star" => "#FFD700",
                    "planet" => "#00BFFF",
                    "moon" => "#D3D3D3",
                    "asteroid" => "#F4A460",
                    _ => "#FFFFFF"
                };

                sb.AppendLine($"  <circle cx=\"{Fmt(sx)}\" cy=\"{Fmt(sy)}\" r=\"{Fmt(r)}\" fill=\"{fill}\" stroke=\"#FFFFFF\" stroke-width=\"1\" />");
                sb.AppendLine($"  <text x=\"{Fmt(sx + r + 5)}\" y=\"{Fmt(sy - 3)}\" fill=\"#FFFFFF\" font-family=\"sans-serif\" font-size=\"12\" font-weight=\"bold\">{EscapeXml(body.Name)}</text>");
                sb.AppendLine($"  <text x=\"{Fmt(sx + r + 5)}\" y=\"{Fmt(sy + 11)}\" fill=\"#90EE90\" font-family=\"sans-serif\" font-size=\"10\">Sklad: {body.Warehouse}</text>");
            }

            // 3. Plánované trasy a vektorové ikony transportních lodí podle jejich typu
            foreach (var lod in CurrentScenario.Ships)
            {
                double sx = cx + lod.CurrentX * scale;
                double sy = cy + lod.CurrentY * scale;
                if (lod.Stav != LodStav.NA_CESTE) sy -= 18;

                if (lod.Stav == LodStav.NA_CESTE)
                {
                    var targetBody = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == lod.TargetBodyName);
                    if (targetBody != null)
                    {
                        var (tx, ty) = VypoctiFyzikalniPozici(targetBody, _totalSimDays);
                        double tsx = cx + tx * scale;
                        double tsy = cy + ty * scale;
                        sb.AppendLine($"  <line x1=\"{Fmt(sx)}\" y1=\"{Fmt(sy)}\" x2=\"{Fmt(tsx)}\" y2=\"{Fmt(tsy)}\" stroke=\"#38BDF8\" stroke-width=\"1.2\" stroke-dasharray=\"5,4\" />");
                    }
                }

                double angle = lod.Stav == LodStav.NA_CESTE ? lod.HeadingAngleDeg : 0;
                sb.AppendLine($"  <g transform=\"translate({Fmt(sx)},{Fmt(sy)}) rotate({Fmt(angle)})\">");

                string shipColor;
                if (lod.Capacity >= 80)
                {
                    shipColor = "#FBBF24";
                    sb.AppendLine("    <rect x=\"-10\" y=\"-4\" width=\"20\" height=\"13\" fill=\"#475569\" stroke=\"#94A3B8\" stroke-width=\"0.8\" />");
                    sb.AppendLine("    <polygon points=\"-3.5,-14 3.5,-14 5.5,-7 4.5,11 -4.5,11 -5.5,-7\" fill=\"#D97706\" stroke=\"#FFFFFF\" stroke-width=\"0.9\" />");
                }
                else if (lod.Speed >= 0.4 || lod.Capacity <= 25)
                {
                    shipColor = "#38BDF8";
                    sb.AppendLine("    <polygon points=\"0,-6 -12,6 -12,9 -4,6 4,6 12,9 12,6\" fill=\"#0284C7\" stroke=\"#7DD3FC\" stroke-width=\"0.8\" />");
                    sb.AppendLine("    <polygon points=\"0,-14 -3.2,-3 -3.5,8 3.5,8 3.2,-3\" fill=\"#38BDF8\" stroke=\"#FFFFFF\" stroke-width=\"0.9\" />");
                }
                else
                {
                    shipColor = "#FB923C";
                    sb.AppendLine("    <polygon points=\"0,-4 -11.5,6.5 -11.5,9 -4.5,7.5 4.5,7.5 11.5,9 11.5,6.5\" fill=\"#EA580C\" stroke=\"#FED7AA\" stroke-width=\"0.8\" />");
                    sb.AppendLine("    <polygon points=\"0,-13 -3.8,-5 -4.5,8.5 4.5,8.5 3.8,-5\" fill=\"#FB923C\" stroke=\"#FFFFFF\" stroke-width=\"0.9\" />");
                }

                sb.AppendLine("  </g>");
                sb.AppendLine($"  <text x=\"{Fmt(sx + 13)}\" y=\"{Fmt(sy + 4)}\" fill=\"{shipColor}\" font-family=\"sans-serif\" font-size=\"11\">{EscapeXml(lod.Name)} ({lod.CurrentLoad}/{lod.Capacity})</text>");
            }

            sb.AppendLine("</svg>");

            string fileName = $"spacetraffic_{DateTime.Now:yyyyMMdd_HHmmss}.svg";
            string fullPath = System.IO.Path.GetFullPath(fileName);
            File.WriteAllText(fullPath, sb.ToString(), Encoding.UTF8);

            if (BottomHintText != null)
            {
                BottomHintText.Text = $"✔ Uloženo do: {fullPath}";
            }
        }
        catch (Exception ex)
        {
            if (BottomHintText != null)
            {
                BottomHintText.Text = $"Chyba exportu SVG: {ex.Message}";
            }
        }
    }

    // Aktualizuje text o rychlosti nebo pauze v levém horním rohu
    private void AktualizujStatusText()
    {
        if (SimStatusText == null) return;
        if (_isPaused)
        {
            SimStatusText.Text = "POZASTAVENO";
            SimStatusText.Foreground = Brushes.Orange;
        }
        else
        {
            SimStatusText.Text = $"Rychlost: {_simSpeedMultiplier:0.0}x";
            SimStatusText.Foreground = Brush.Parse("#00FFCC");
        }
    }

    // Zpracuje kliknutí na plátno: pravé tlačítko zahájí posun (Pan), levé vybere loď nebo těleso
    private void SpaceCanvas_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        this.Focus();
        if (CurrentScenario == null) return;

        var point = e.GetCurrentPoint(SpaceCanvas);
        if (point.Properties.IsRightButtonPressed)
        {
            _isPanning = true;
            _lastPanMousePos = point.Position;
            e.Pointer.Capture(SpaceCanvas);
            e.Handled = true;
            return;
        }

        var clickPt = point.Position;

        // Kontrola kliknutí na loď
        Lod? nejblizsiLod = null;
        double minLodDist = 20.0;

        foreach (var lod in CurrentScenario.Ships)
        {
            var (sx, sy) = FyzikalniNaObrazovkove(lod.CurrentX, lod.CurrentY);
            if (lod.Stav != LodStav.NA_CESTE) sy -= 18;

            double dist = Vzdalenost(clickPt.X - sx, clickPt.Y - sy);
            if (dist < minLodDist)
            {
                minLodDist = dist;
                nejblizsiLod = lod;
            }
        }

        if (nejblizsiLod != null)
        {
            VyberLod(nejblizsiLod);
            return;
        }

        // Kontrola kliknutí na vesmírné těleso
        VesmirneTeleso? nejblizsiTeleso = null;
        double minBodyDist = double.MaxValue;

        foreach (var body in CurrentScenario.Bodies)
        {
            var (px, py) = VypoctiFyzikalniPozici(body, _totalSimDays);
            var (sx, sy) = FyzikalniNaObrazovkove(px, py);

            double visualRadius = _bodyVisuals.TryGetValue(body, out var vis) ? vis.BodyShape.Width / 2.0 : 10.0;
            double hitRadius = Math.Max(16.0, visualRadius + 6.0);

            double dist = Vzdalenost(clickPt.X - sx, clickPt.Y - sy);
            if (dist <= hitRadius && dist < minBodyDist)
            {
                minBodyDist = dist;
                nejblizsiTeleso = body;
            }
        }

        if (nejblizsiTeleso != null)
        {
            VyberTeleso(nejblizsiTeleso);
        }
    }

    // Označí vybrané těleso a vykreslí jeho graf skladu
    private void VyberTeleso(VesmirneTeleso? teleso)
    {
        _selectedBody = teleso;
        foreach (var kvp in _bodyVisuals)
        {
            kvp.Value.SelectionRing.IsVisible = (kvp.Key == _selectedBody);
        }

        if (_selectedBody != null)
        {
            ChartTitleText.Text = $"Časový průběh ({_selectedBody.Name})";
            ChartHintText.IsVisible = false;
            PrekresliGrafSkladu();
        }
    }

    // Označí vybranou loď a zobrazí její informace v panelu
    private void VyberLod(Lod? lod)
    {
        _selectedShip = lod;
        foreach (var kvp in _shipVisuals)
        {
            kvp.Value.SelectionRing.IsVisible = (kvp.Key == _selectedShip);
        }

        bool hasShip = _selectedShip != null;
        ClearShipSelectionBtn.IsVisible = hasShip;
        ShipInfoPlaceholder.IsVisible = !hasShip;
        ShipDetailsGrid.IsVisible = hasShip;

        if (!hasShip)
        {
            SelectedShipTitle.Text = "Vybraná loď: (žádná)";
            if (_selectedShipPastPath != null) _selectedShipPastPath.IsVisible = false;
            if (_selectedShipPlannedLine != null) _selectedShipPlannedLine.IsVisible = false;
            if (_selectedShipEtaLabel != null) _selectedShipEtaLabel.IsVisible = false;
        }
        else
        {
            SelectedShipTitle.Text = $"Vybraná loď: {_selectedShip!.Name}";
            AktualizujPanelVybraneLodi();
        }
    }

    // Vypočítá globální fyzikální polohu tělesa na kruhové dráze (včetně rodičovských těles)
    private (double X, double Y) VypoctiFyzikalniPozici(VesmirneTeleso teleso, double simDays)
    {
        double uhelRad = (teleso.InitialAngle + teleso.AngularSpeed * simDays) * (Math.PI / 180.0);

        double lokX = teleso.OrbitRadius * Math.Cos(uhelRad);
        double lokY = -teleso.OrbitRadius * Math.Sin(uhelRad);

        if (!string.IsNullOrEmpty(teleso.ParentName) && CurrentScenario != null)
        {
            var parent = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == teleso.ParentName);
            if (parent != null)
            {
                var (pX, pY) = VypoctiFyzikalniPozici(parent, simDays);
                return (pX + lokX, pY + lokY);
            }
        }

        return (lokX, lokY);
    }

    // Vypočítá aktuální měřítko zobrazení včetně přiblížení (_zoomFactor)
    private double VypoctiAktualniMeritko(double canvasW, double canvasH)
    {
        double margin = 65;
        double baseScale = Math.Min(
            (canvasW - 2 * margin) / (2 * _maxSystemRadius),
            (canvasH - 2 * margin) / (2 * _maxSystemRadius));

        if (baseScale <= 0) baseScale = 1.0;
        return baseScale * _zoomFactor;
    }

    // Převede fyzikální souřadnice na pixelové souřadnice plátna (včetně Zoom & Pan)
    private (double ScreenX, double ScreenY) FyzikalniNaObrazovkove(double physX, double physY)
    {
        double canvasW = SpaceCanvas.Bounds.Width > 0 ? SpaceCanvas.Bounds.Width : 800;
        double canvasH = SpaceCanvas.Bounds.Height > 0 ? SpaceCanvas.Bounds.Height : 600;
        double scale = VypoctiAktualniMeritko(canvasW, canvasH);

        double centerX = canvasW / 2.0 + _panOffsetX;
        double centerY = canvasH / 2.0 + _panOffsetY;

        return (centerX + physX * scale, centerY + physY * scale);
    }

    // Provede jeden simulační den (produkce ve skladech, pohyb/překládka lodí, uložení historie)
    private void ProvedSimulacniKrok(int dayIndex)
    {
        DateTime currentSimDate = _startDate.AddDays(dayIndex);
        SimulationTimeText.Text = currentSimDate.ToString("dd. MM. yyyy");

        if (CurrentScenario == null) return;

        // Produkce ve skladech
        foreach (var body in CurrentScenario.Bodies)
        {
            if (body.ProdMax > 0)
            {
                int vyprodukovano = _random.Next(body.ProdMin, body.ProdMax + 1);
                body.Warehouse += vyprodukovano;
                if (body.Warehouse > body.MaxObservedWarehouse)
                {
                    body.MaxObservedWarehouse = body.Warehouse;
                }
            }
        }

        // Simulace lodí
        foreach (var lod in CurrentScenario.Ships)
        {
            ProvedSimulaciLodi(lod, dayIndex);
        }

        // Záznam stavu skladů pro graf
        foreach (var body in CurrentScenario.Bodies)
        {
            body.WarehouseHistory.Add((dayIndex, body.Warehouse));
        }

        if (_selectedBody != null)
        {
            PrekresliGrafSkladu();
        }
    }

    // Řídí stavový automat jedné lodi (let k cíli, vykládku, nakládku a volbu nové destinace)
    private void ProvedSimulaciLodi(Lod lod, int dayIndex)
    {
        if (CurrentScenario == null) return;

        if (lod.Stav == LodStav.NA_CESTE)
        {
            lod.CurrentTripPath.Add((lod.CurrentX, lod.CurrentY));

            var targetBody = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == lod.TargetBodyName);
            if (targetBody == null) return;

            var (targetX, targetY) = VypoctiFyzikalniPozici(targetBody, dayIndex);
            double dx = targetX - lod.CurrentX;
            double dy = targetY - lod.CurrentY;
            double vzdalenost = Vzdalenost(dx, dy);

            if (vzdalenost < lod.Speed)
            {
                lod.CurrentX = targetX;
                lod.CurrentY = targetY;
                lod.StartBodyName = lod.TargetBodyName;
                lod.Stav = lod.CurrentLoad > 0 ? LodStav.VYKLADKA : LodStav.NAKLADKA;
                lod.DobaCekaniDni = 0;
                lod.CurrentTripPath.Clear();
            }
            else if (vzdalenost > 0.0001)
            {
                AktualizujSmerLodi(lod, dx, dy, vzdalenost);
            }
            return;
        }

        // Loď je zakotvena u tělesa
        var currentBody = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == lod.StartBodyName);
        if (currentBody != null)
        {
            var (bx, by) = VypoctiFyzikalniPozici(currentBody, dayIndex);
            lod.CurrentX = bx;
            lod.CurrentY = by;
        }

        int zbyvajiciKapacitaDne = lod.TransferSpeed;

        if (lod.Stav == LodStav.VYKLADKA)
        {
            int vylozeno = Math.Min(lod.CurrentLoad, zbyvajiciKapacitaDne);
            lod.CurrentLoad -= vylozeno;
            zbyvajiciKapacitaDne -= vylozeno;

            if (currentBody != null)
            {
                currentBody.Warehouse += vylozeno;
                if (currentBody.Warehouse > currentBody.MaxObservedWarehouse)
                {
                    currentBody.MaxObservedWarehouse = currentBody.Warehouse;
                }
            }

            if (lod.CurrentLoad == 0)
            {
                lod.Stav = LodStav.NAKLADKA;
                lod.DobaCekaniDni = 0;
            }
        }

        if (lod.Stav == LodStav.NAKLADKA)
        {
            int volnoVLodi = lod.Capacity - lod.CurrentLoad;
            int kDispoziciVeSkladu = currentBody?.Warehouse ?? 0;

            int maxMozneNalozeniDnes = Math.Min(volnoVLodi, zbyvajiciKapacitaDne);
            int nalozeno = Math.Min(maxMozneNalozeniDnes, kDispoziciVeSkladu);

            lod.CurrentLoad += nalozeno;
            if (currentBody != null)
            {
                currentBody.Warehouse -= nalozeno;
            }

            lod.DobaCekaniDni++;

            // Kontrola podmínky odletu podle strategie
            bool ukoncitNakladku = lod.Strategy switch
            {
                LoadStrategies.FULL => lod.CurrentLoad >= lod.Capacity,
                LoadStrategies.IMMEDIATE => lod.CurrentLoad > 0 &&
                                            (lod.CurrentLoad >= lod.Capacity || nalozeno < maxMozneNalozeniDnes),
                LoadStrategies.MAX_LOADTIME => lod.CurrentLoad > 0 &&
                                               (lod.CurrentLoad >= lod.Capacity || lod.DobaCekaniDni > lod.MaxLoadTime),
                _ => lod.CurrentLoad > 0
            };

            if (ukoncitNakladku && lod.CurrentLoad > 0)
            {
                string dalsiCil = VyberDalsiDestinaci(lod.StartBodyName);
                if (!string.IsNullOrEmpty(dalsiCil) && dalsiCil != lod.StartBodyName)
                {
                    lod.TargetBodyName = dalsiCil;
                    lod.Stav = LodStav.NA_CESTE;
                    lod.DobaCekaniDni = 0;

                    lod.CurrentTripPath.Clear();
                    lod.CurrentTripPath.Add((lod.CurrentX, lod.CurrentY));
                    lod.LastGridX = -1;
                    lod.LastGridY = -1;

                    var nextTargetBody = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == dalsiCil);
                    if (nextTargetBody != null)
                    {
                        var (tx, ty) = VypoctiFyzikalniPozici(nextTargetBody, dayIndex);
                        double dx = tx - lod.CurrentX;
                        double dy = ty - lod.CurrentY;
                        double dist = Vzdalenost(dx, dy);
                        if (dist > 0.0001)
                        {
                            AktualizujSmerLodi(lod, dx, dy, dist);
                        }
                    }
                }
            }
        }
    }

    // Nastaví jednotkový směrový vektor lodi a úhel natočení její ikony
    private static void AktualizujSmerLodi(Lod lod, double dx, double dy, double distance)
    {
        lod.DirX = dx / distance;
        lod.DirY = dy / distance;
        lod.HeadingAngleDeg = Math.Atan2(lod.DirY, lod.DirX) * (180.0 / Math.PI) + 90.0;
    }

    // Náhodně zvolí další cíl podle vah pravděpodobnosti z odletové tabulky
    private string VyberDalsiDestinaci(string sourceBodyName)
    {
        if (CurrentScenario == null) return string.Empty;

        var mozne = CurrentScenario.Destinations.Where(d => d.Source == sourceBodyName).ToList();
        if (mozne.Count == 0) return sourceBodyName;

        int celkovaSuma = mozne.Sum(d => d.Probability);
        if (celkovaSuma <= 0) return mozne[0].Target;

        int hod = _random.Next(1, celkovaSuma + 1);
        int mezipoucet = 0;

        foreach (var dest in mozne)
        {
            mezipoucet += dest.Probability;
            if (hod <= mezipoucet) return dest.Target;
        }

        return mozne[0].Target;
    }

    // Započítá průlet lodi při vstupu do nového segmentu mřížky heat-mapy
    private void ZaznamenejPrůletDoMrizky(Lod lod)
    {
        double normX = (lod.CurrentX + _maxSystemRadius) / (2.0 * _maxSystemRadius);
        double normY = (lod.CurrentY + _maxSystemRadius) / (2.0 * _maxSystemRadius);

        int gx = (int)(normX * GridResolution);
        int gy = (int)(normY * GridResolution);

        if (gx < 0 || gx >= GridResolution || gy < 0 || gy >= GridResolution)
            return;

        if (gx != lod.LastGridX || gy != lod.LastGridY)
        {
            lod.LastGridX = gx;
            lod.LastGridY = gy;
            _trafficGrid[gx, gy]++;

            if (_trafficGrid[gx, gy] > _maxTrafficCount)
            {
                _maxTrafficCount = _trafficGrid[gx, gy];
            }
            _heatmapDirty = true;
        }
    }

    // Překreslí pixely bitmapy heat-mapy a aktualizuje hodnoty v legendě
    private void AktualizujHeatmapBitmapu()
    {
        if (_heatmapBitmap == null || !_heatmapDirty) return;
        _heatmapDirty = false;

        int[] pixels = new int[GridResolution * GridResolution];
        for (int y = 0; y < GridResolution; y++)
        {
            for (int x = 0; x < GridResolution; x++)
            {
                uint bgra = VypoctiBarvuHeatmapy(_trafficGrid[x, y], _maxTrafficCount);
                pixels[y * GridResolution + x] = unchecked((int)bgra);
            }
        }

        using (var fb = _heatmapBitmap.Lock())
        {
            Marshal.Copy(pixels, 0, fb.Address, pixels.Length);
        }

        LegendMinText.Text = "0";
        LegendMidText.Text = $"{Math.Max(1, _maxTrafficCount / 2)}";
        LegendMaxText.Text = $"{_maxTrafficCount}+";

        if (_heatmapImage != null && _isHeatmapVisible)
        {
            _heatmapImage.InvalidateVisual();
        }
    }

    // Převede počet průletů segmentem na barvu BGRA (modrá -> zelená -> žlutá -> červená)
    private static uint VypoctiBarvuHeatmapy(int count, int maxCount)
    {
        if (count <= 0)
        {
            return 0x00000000;
        }

        double t = Math.Sqrt((double)count / Math.Max(1, maxCount));
        t = Math.Clamp(t, 0.0, 1.0);

        byte r, g, b;
        if (t < 0.25)
        {
            double k = t / 0.25;
            r = 10;
            g = (byte)(30 + k * 120);
            b = (byte)(120 + k * 135);
        }
        else if (t < 0.5)
        {
            double k = (t - 0.25) / 0.25;
            r = 0;
            g = (byte)(150 + k * 80);
            b = (byte)(255 * (1.0 - k));
        }
        else if (t < 0.75)
        {
            double k = (t - 0.5) / 0.25;
            r = (byte)(255 * k);
            g = 235;
            b = 0;
        }
        else
        {
            double k = (t - 0.75) / 0.25;
            r = 255;
            g = (byte)(235 * (1.0 - k));
            b = (byte)(40 * k);
        }

        byte a = (byte)(110 + t * 125);
        uint pr = (uint)((r * a) / 255);
        uint pg = (uint)((g * a) / 255);
        uint pb = (uint)((b * a) / 255);

        return ((uint)a << 24) | (pr << 16) | (pg << 8) | pb;
    }

    // Vykreslí čárový graf vývoje skladu vybraného tělesa s popsanými osami
    private void PrekresliGrafSkladu()
    {
        if (_selectedBody == null || WarehouseChartCanvas == null) return;

        WarehouseChartCanvas.Children.Clear();

        double w = WarehouseChartCanvas.Bounds.Width > 20 ? WarehouseChartCanvas.Bounds.Width : 248;
        double h = WarehouseChartCanvas.Bounds.Height > 20 ? WarehouseChartCanvas.Bounds.Height : 175;

        double padLeft = 38;
        double padRight = 12;
        double padTop = 16;
        double padBottom = 26;

        double plotW = Math.Max(10, w - padLeft - padRight);
        double plotH = Math.Max(10, h - padTop - padBottom);

        var history = _selectedBody.WarehouseHistory;
        if (history.Count == 0) return;

        int minDay = history.First().Day;
        int maxDay = Math.Max(minDay + 1, history.Last().Day);
        int maxVal = Math.Max(10, history.Max(p => p.Warehouse));
        int yAxisMax = (int)(Math.Ceiling(maxVal / 10.0) * 10);

        // Mřížka a popisky osy Y
        int[] yTicks = { 0, yAxisMax / 2, yAxisMax };
        foreach (int val in yTicks)
        {
            double normY = (double)val / yAxisMax;
            double py = padTop + plotH * (1.0 - normY);

            var gridLine = new Line
            {
                StartPoint = new Point(padLeft, py),
                EndPoint = new Point(padLeft + plotW, py),
                Stroke = Brush.Parse("#22FFFFFF"),
                StrokeThickness = 1
            };
            WarehouseChartCanvas.Children.Add(gridLine);

            var yLabel = new TextBlock
            {
                Text = val.ToString(),
                Foreground = Brush.Parse("#A0A0B8"),
                FontSize = 9,
                Width = padLeft - 4,
                TextAlignment = TextAlignment.Right
            };
            Canvas.SetLeft(yLabel, 0);
            Canvas.SetTop(yLabel, py - 6);
            WarehouseChartCanvas.Children.Add(yLabel);
        }

        var yAxisTitle = new TextBlock
        {
            Text = "Jednotky ↑",
            Foreground = Brush.Parse("#707090"),
            FontSize = 9
        };
        Canvas.SetLeft(yAxisTitle, 4);
        Canvas.SetTop(yAxisTitle, 1);
        WarehouseChartCanvas.Children.Add(yAxisTitle);

        // Osy X a Y
        WarehouseChartCanvas.Children.Add(new Line
        {
            StartPoint = new Point(padLeft, padTop),
            EndPoint = new Point(padLeft, padTop + plotH),
            Stroke = Brush.Parse("#80FFFFFF"),
            StrokeThickness = 1
        });
        WarehouseChartCanvas.Children.Add(new Line
        {
            StartPoint = new Point(padLeft, padTop + plotH),
            EndPoint = new Point(padLeft + plotW, padTop + plotH),
            Stroke = Brush.Parse("#80FFFFFF"),
            StrokeThickness = 1
        });

        // Popisky osy X
        var startDateLabel = new TextBlock
        {
            Text = _startDate.AddDays(minDay).ToString("dd.MM."),
            Foreground = Brush.Parse("#A0A0B8"),
            FontSize = 9
        };
        Canvas.SetLeft(startDateLabel, padLeft);
        Canvas.SetTop(startDateLabel, padTop + plotH + 4);
        WarehouseChartCanvas.Children.Add(startDateLabel);

        var endDateLabel = new TextBlock
        {
            Text = _startDate.AddDays(maxDay).ToString("dd.MM."),
            Foreground = Brush.Parse("#A0A0B8"),
            FontSize = 9
        };
        Canvas.SetLeft(endDateLabel, padLeft + plotW - 28);
        Canvas.SetTop(endDateLabel, padTop + plotH + 4);
        WarehouseChartCanvas.Children.Add(endDateLabel);

        var axisTitle = new TextBlock
        {
            Text = "Čas (dny) →",
            Foreground = Brush.Parse("#707090"),
            FontSize = 9
        };
        Canvas.SetLeft(axisTitle, padLeft + plotW / 2 - 22);
        Canvas.SetTop(axisTitle, padTop + plotH + 4);
        WarehouseChartCanvas.Children.Add(axisTitle);

        // Křivka vývoje
        var polyline = new Polyline
        {
            Stroke = Brush.Parse("#38BDF8"),
            StrokeThickness = 2
        };

        var points = new List<Point>(history.Count);
        foreach (var (day, warehouse) in history)
        {
            double normX = (double)(day - minDay) / (maxDay - minDay);
            double normY = (double)warehouse / yAxisMax;

            double px = padLeft + normX * plotW;
            double py = padTop + plotH * (1.0 - normY);
            points.Add(new Point(px, py));
        }

        polyline.Points = points;
        WarehouseChartCanvas.Children.Add(polyline);

        if (points.Count > 0)
        {
            var lastPt = points.Last();
            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = Brush.Parse("#00FFCC")
            };
            Canvas.SetLeft(dot, lastPt.X - 3);
            Canvas.SetTop(dot, lastPt.Y - 3);
            WarehouseChartCanvas.Children.Add(dot);
        }
    }

    // Hlavní snímková smyčka: měří uplynulý čas, spouští simulační kroky a aktualizuje scénu
    private void RenderTimer_Tick(object? sender, EventArgs e)
    {
        if (CurrentScenario == null) return;

        double nowSeconds = _stopwatch.Elapsed.TotalSeconds;
        double realDelta = nowSeconds - _lastElapsedSeconds;
        _lastElapsedSeconds = nowSeconds;

        double deltaDays = 0.0;
        if (!_isPaused && realDelta > 0)
        {
            deltaDays = realDelta * _simSpeedMultiplier;
            _totalSimDays += deltaDays;
        }

        // Dohnání simulačních dnů podle reálně uplynulého času
        int targetSimDay = (int)Math.Floor(_totalSimDays);
        while (_completedSimDays < targetSimDay)
        {
            _completedSimDays++;
            ProvedSimulacniKrok(_completedSimDays);
        }

        double canvasW = SpaceCanvas.Bounds.Width > 0 ? SpaceCanvas.Bounds.Width : 800;
        double canvasH = SpaceCanvas.Bounds.Height > 0 ? SpaceCanvas.Bounds.Height : 600;
        double scale = VypoctiAktualniMeritko(canvasW, canvasH);

        if (_heatmapImage != null)
        {
            var (leftX, topY) = FyzikalniNaObrazovkove(-_maxSystemRadius, -_maxSystemRadius);
            double mapPixelSize = 2.0 * _maxSystemRadius * scale;
            Canvas.SetLeft(_heatmapImage, leftX);
            Canvas.SetTop(_heatmapImage, topY);
            _heatmapImage.Width = mapPixelSize;
            _heatmapImage.Height = mapPixelSize;
        }

        // Animované pulzování výběrových kroužků v čase
        double pulseOpacity = 0.55 + 0.45 * Math.Sin(nowSeconds * 6.0);

        // Aktualizace vesmírných těles
        foreach (var body in CurrentScenario.Bodies)
        {
            if (!_bodyVisuals.TryGetValue(body, out var vis)) continue;

            var (physX, physY) = VypoctiFyzikalniPozici(body, _totalSimDays);
            var (screenX, screenY) = FyzikalniNaObrazovkove(physX, physY);

            if (vis.OrbitLine != null && !string.IsNullOrEmpty(body.ParentName))
            {
                var parent = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == body.ParentName);
                if (parent != null)
                {
                    var (pX, pY) = VypoctiFyzikalniPozici(parent, _totalSimDays);
                    var (parentSX, parentSY) = FyzikalniNaObrazovkove(pX, pY);

                    double orbitDiameter = body.OrbitRadius * 2 * scale;
                    vis.OrbitLine.Width = orbitDiameter;
                    vis.OrbitLine.Height = orbitDiameter;
                    Canvas.SetLeft(vis.OrbitLine, parentSX - orbitDiameter / 2);
                    Canvas.SetTop(vis.OrbitLine, parentSY - orbitDiameter / 2);
                }
            }

            double drawSize = vis.BodyShape.Width;

            Canvas.SetLeft(vis.BodyShape, screenX - drawSize / 2);
            Canvas.SetTop(vis.BodyShape, screenY - drawSize / 2);

            Canvas.SetLeft(vis.SelectionRing, screenX - vis.SelectionRing.Width / 2);
            Canvas.SetTop(vis.SelectionRing, screenY - vis.SelectionRing.Height / 2);
            vis.SelectionRing.Opacity = pulseOpacity;

            Canvas.SetLeft(vis.Label, screenX + drawSize / 2 + 4);
            Canvas.SetTop(vis.Label, screenY - 14);

            double maxRef = body.MaxObservedWarehouse > 0 ? body.MaxObservedWarehouse : 100.0;
            double fillRatio = Math.Clamp(body.Warehouse / maxRef, 0.0, 1.0);

            double barX = screenX - 18;
            double barY = screenY + drawSize / 2 + 4;

            Canvas.SetLeft(vis.WarehouseBg, barX);
            Canvas.SetTop(vis.WarehouseBg, barY);

            vis.WarehouseFg.Width = 36 * fillRatio;
            Canvas.SetLeft(vis.WarehouseFg, barX);
            Canvas.SetTop(vis.WarehouseFg, barY);

            vis.WarehouseText.Text = $"{body.Warehouse}";
            Canvas.SetLeft(vis.WarehouseText, barX);
            Canvas.SetTop(vis.WarehouseText, barY + 5);
        }

        // Aktualizace pohybu, zážehu motorů a zobrazení lodí
        foreach (var lod in CurrentScenario.Ships)
        {
            if (!_shipVisuals.TryGetValue(lod, out var vis)) continue;

            if (lod.Stav == LodStav.NA_CESTE)
            {
                lod.CurrentX += lod.DirX * lod.Speed * deltaDays;
                lod.CurrentY += lod.DirY * lod.Speed * deltaDays;
                vis.Rotation.Angle = lod.HeadingAngleDeg;

                // Animace plamene trysek při letu
                vis.EngineFlameGroup.IsVisible = !_isPaused;
                double flicker = 1.15 + 0.35 * Math.Sin(nowSeconds * 28.0 + lod.Speed * 10.0);
                vis.FlameScale.ScaleY = flicker;
                vis.EngineFlameGroup.Opacity = 0.75 + 0.25 * Math.Sin(nowSeconds * 35.0);

                ZaznamenejPrůletDoMrizky(lod);
            }
            else
            {
                var dockedBody = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == lod.StartBodyName);
                if (dockedBody != null)
                {
                    var (bX, bY) = VypoctiFyzikalniPozici(dockedBody, _totalSimDays);
                    lod.CurrentX = bX;
                    lod.CurrentY = bY;
                }
                vis.Rotation.Angle = 0;
                vis.EngineFlameGroup.IsVisible = false;
            }

            var (screenX, screenY) = FyzikalniNaObrazovkove(lod.CurrentX, lod.CurrentY);
            if (lod.Stav != LodStav.NA_CESTE) screenY -= 18;

            Canvas.SetLeft(vis.ShipContainer, screenX);
            Canvas.SetTop(vis.ShipContainer, screenY);

            Canvas.SetLeft(vis.EngineFlameGroup, screenX);
            Canvas.SetTop(vis.EngineFlameGroup, screenY);

            Canvas.SetLeft(vis.SelectionRing, screenX - vis.SelectionRing.Width / 2);
            Canvas.SetTop(vis.SelectionRing, screenY - vis.SelectionRing.Height / 2);
            vis.SelectionRing.Opacity = pulseOpacity;

            vis.Label.Text = $"{lod.Name} ({lod.CurrentLoad}/{lod.Capacity})";
            Canvas.SetLeft(vis.Label, screenX + 14);
            Canvas.SetTop(vis.Label, screenY - 7);

            vis.StatusArrow.Text = lod.Stav switch
            {
                LodStav.VYKLADKA => "↓",
                LodStav.NAKLADKA => "↑",
                _ => ""
            };
            vis.StatusArrow.Foreground = lod.Stav == LodStav.VYKLADKA ? Brushes.DeepSkyBlue : Brushes.LimeGreen;

            Canvas.SetLeft(vis.StatusArrow, screenX - 19);
            Canvas.SetTop(vis.StatusArrow, screenY - 9);
        }

        AktualizujHeatmapBitmapu();
        AktualizujTrajektoriiVybraneLodi();
    }

    // Vykreslí uletěnou a plánovanou trajektorii vybrané lodi a popisek ETA
    private void AktualizujTrajektoriiVybraneLodi()
    {
        if (_selectedShip == null || CurrentScenario == null ||
            _selectedShipPastPath == null || _selectedShipPlannedLine == null || _selectedShipEtaLabel == null)
        {
            return;
        }

        AktualizujPanelVybraneLodi();

        if (_selectedShip.Stav != LodStav.NA_CESTE)
        {
            _selectedShipPastPath.IsVisible = false;
            _selectedShipPlannedLine.IsVisible = false;
            _selectedShipEtaLabel.IsVisible = false;
            return;
        }

        var targetBody = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == _selectedShip.TargetBodyName);
        if (targetBody == null) return;

        var pastPoints = new List<Point>();
        foreach (var (px, py) in _selectedShip.CurrentTripPath)
        {
            var (sx, sy) = FyzikalniNaObrazovkove(px, py);
            pastPoints.Add(new Point(sx, sy));
        }
        var (currSX, currSY) = FyzikalniNaObrazovkove(_selectedShip.CurrentX, _selectedShip.CurrentY);
        pastPoints.Add(new Point(currSX, currSY));

        _selectedShipPastPath.Points = pastPoints;
        _selectedShipPastPath.IsVisible = pastPoints.Count >= 2;

        var (targetPhysX, targetPhysY) = VypoctiFyzikalniPozici(targetBody, _totalSimDays);
        var (targetSX, targetSY) = FyzikalniNaObrazovkove(targetPhysX, targetPhysY);

        _selectedShipPlannedLine.StartPoint = new Point(currSX, currSY);
        _selectedShipPlannedLine.EndPoint = new Point(targetSX, targetSY);
        _selectedShipPlannedLine.IsVisible = true;

        double dist = Vzdalenost(targetPhysX - _selectedShip.CurrentX, targetPhysY - _selectedShip.CurrentY);
        double etaDays = _selectedShip.Speed > 0 ? dist / _selectedShip.Speed : 0;

        _selectedShipEtaLabel.Text = $"ETA: {etaDays:0.0} d";
        _selectedShipEtaLabel.IsVisible = true;
        Canvas.SetLeft(_selectedShipEtaLabel, currSX + 14);
        Canvas.SetTop(_selectedShipEtaLabel, currSY + 8);
    }

    // Aktualizuje textové údaje o vybrané lodi v postranním panelu
    private void AktualizujPanelVybraneLodi()
    {
        if (_selectedShip == null || CurrentScenario == null) return;

        ShipStateText.Text = _selectedShip.Stav switch
        {
            LodStav.NA_CESTE => "Na cestě",
            LodStav.VYKLADKA => "Zakotveno (vykládka)",
            LodStav.NAKLADKA => "Zakotveno (nakládka)",
            _ => "-"
        };

        ShipRouteText.Text = _selectedShip.Stav == LodStav.NA_CESTE
            ? $"{_selectedShip.StartBodyName} → {_selectedShip.TargetBodyName}"
            : $"{_selectedShip.StartBodyName} (zakotveno)";

        ShipLoadText.Text = $"{_selectedShip.CurrentLoad} / {_selectedShip.Capacity}";
        ShipSpeedText.Text = $"{_selectedShip.Speed:0.000} j/d";

        if (_selectedShip.Stav == LodStav.NA_CESTE)
        {
            var targetBody = CurrentScenario.Bodies.FirstOrDefault(b => b.Name == _selectedShip.TargetBodyName);
            if (targetBody != null && _selectedShip.Speed > 0)
            {
                var (tx, ty) = VypoctiFyzikalniPozici(targetBody, _totalSimDays);
                double dist = Vzdalenost(tx - _selectedShip.CurrentX, ty - _selectedShip.CurrentY);
                double eta = dist / _selectedShip.Speed;
                ShipEtaText.Text = $"{eta:0.0} d";
            }
            else
            {
                ShipEtaText.Text = "-";
            }
        }
        else
        {
            ShipEtaText.Text = "V cíli";
        }
    }
}