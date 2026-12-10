using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Prism;

public partial class MainWindow
{
    private static readonly string[] ShapeNames = { "Крест", "Т-форма", "Точка", "Кольцо", "Диагональ", "Шеврон", "Уголки", "Котик" };
    private static readonly string[] Colors = { "#FAFCFF", "#B6FFDB", "#6DE3FF", "#A7B8FF", "#FF92AA", "#FFE493", "#ACFF61" };

    private static readonly string[] OutlineColors = { "#000000", "#333738", "#FFFFFF", "#D9C59F", "#3E6980", "#AC5568" };

    private sealed record SliderBinding(Slider Input, TextBlock Label, TextBox Value, TextBlock Units, Func<Reticle, int> Read,
        Func<Reticle, bool> Enabled);
    private readonly List<SliderBinding> _sliders = new();
    private bool _synchronizing;
    private int _zoom = 4;
    private (Button Button, FrameworkElement Panel)[] _tuningGroups = Array.Empty<(Button, FrameworkElement)>();
    private Button? _activeTuning;

    private void ConfigureEditor()
    {
        _synchronizing = true;
        SceneBox.ItemsSource = new[] { "Контраст", "Сетка", "Светлый", "Тёмный", "Свет и тень", "Шахматный", "Предзакатный", "Свой цвет" };
        SceneBox.SelectedIndex = _settings.CanvasScene;
        _zoom = _settings.CanvasZoom;
        _guidesVisible = _settings.CanvasGuides;
        _tuningGroups = new[]
        {
            (ShapeTool, (FrameworkElement)ShapeDetails),
            (SizeTool, SizeDetails),
            (ColorTool, ColorDetails),
            (OutlineTool, OutlineDetails),
            (PositionTool, PositionDetails)
        };
        SelectTuning(SizeTool);

        foreach (var shape in Enum.GetValues<ReticleShape>())
        {
            var sample = new Reticle { Shape = shape, Length = 6, Gap = 3, DotSize = 6, Outline = false, CenterDot = false };
            var label = ShapeNames[(int)shape];
            var card = new StackPanel();
            card.Children.Add(new PresetGlyph { Width = 32, Height = 28, Reticle = sample });
            card.Children.Add(new TextBlock { Text = label, FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center });
            var button = new Button { Content = card, MinHeight = 55, Padding = new Thickness(1, 0, 1, 3), Margin = new Thickness(3, 0, 3, 0) };
            button.ToolTip = label;
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) => SetReticle(_settings.Reticle with { Shape = shape });
            ShapeButtons.Children.Add(button);
        }

        AddPalette(Palette, Colors, false);
        AddPalette(OutlinePalette, OutlineColors, true);

        AddSlider(GeometrySliders, "Длина", 1, 36, " px", r => r.Length, (r, v) => r with { Length = v }, r => r.Shape != ReticleShape.Dot);
        AddSlider(GeometrySliders, "Зазор", 0, 24, " px", r => r.Gap, (r, v) => r with { Gap = v }, SupportsAngles);
        AddSlider(GeometrySliders, "Толщина", 1, 10, " px", r => r.Thickness, (r, v) => r with { Thickness = v }, r => r.Shape != ReticleShape.Dot);
        AddSlider(GeometrySliders, "Размер точки", 1, 14, " px", r => r.DotSize, (r, v) => r with { DotSize = v }, r => r.CenterDot || r.Shape == ReticleShape.Dot);
        AddSlider(OutlineSliders, "Обводка", 1, 4, " px", r => r.OutlineWidth, (r, v) => r with { OutlineWidth = v }, r => r.Outline);
        AddSlider(ColorControls, "Непрозрачность", 10, 100, "%", r => r.Opacity, (r, v) => r with { Opacity = v });
        AddSlider(OffsetSliders, "По X", -100, 100, " px", r => r.OffsetX, (r, v) => r with { OffsetX = v });
        AddSlider(OffsetSliders, "По Y", -100, 100, " px", r => r.OffsetY, (r, v) => r with { OffsetY = v });

        AddSlider(AngleSliders, "Поворот", -180, 180, "°", r => r.Rotation, (r, v) => r with { Rotation = v }, SupportsAngles);
        AddSlider(VerticalSliders, "Длина по вертикали", 1, 36, " px", r => r.VerticalLength ?? r.Length,
            (r, v) => r with { VerticalLength = v }, r => SupportsArms(r) && r.VerticalLength.HasValue);
        ConfigureAdvancedReticle();

        ConfigureProfiles();
        ConfigureInspector();
        RefreshEditor();
        UpdateDisplayOptions();
    }

    private void AddPalette(Panel panel, string[] palette, bool outline)
    {
        foreach (var color in palette)
        {
            var swatch = new System.Windows.Shapes.Ellipse { Width = 16, Height = 16, Fill = ReticleDrawing.Brush(color) };
            var button = new Button { Content = swatch, MinHeight = 33, Padding = new Thickness(0), Margin = new Thickness(2, 0, 2, 0), ToolTip = color };
            AutomationProperties.SetName(button, outline ? $"Контур {color}" : $"Цвет {color}");
            button.Click += (_, _) => SetReticle(outline ? _settings.Reticle with { OutlineColor = color } : _settings.Reticle with { Color = color });
            panel.Children.Add(button);
        }
    }

    private static bool SupportsArms(Reticle r) =>
        r.Shape is ReticleShape.Cross or ReticleShape.TShape or ReticleShape.Diagonal;

    private static bool SupportsAngles(Reticle r) =>
        r.Shape is not (ReticleShape.Dot or ReticleShape.Ring);

    private void SelectTuning(Button? button)
    {
        _activeTuning = button;
        foreach (var (item, panel) in _tuningGroups)
        {
            var expanded = item == button;
            item.Tag = expanded ? "selected" : null;
            AutomationProperties.SetItemStatus(item, expanded ? "Развёрнуто" : "Свёрнуто");
            panel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void TuningClick(object sender, RoutedEventArgs e)
    {
        var selected = (Button)sender;
        InspectorSearch.Clear();
        SelectTuning(selected);
        InspectorScroll.ScrollToTop();
    }

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Preview.IsMouseCaptured)
        {
            Preview.ReleaseMouseCapture();
            e.Handled = true;
        }
    }

    private void AddSlider(Panel parent, string title, int minimum, int maximum, string units,
        Func<Reticle, int> read, Func<Reticle, int, Reticle> write, Func<Reticle, bool>? enabled = null)
    {
        var row = new StackPanel { Margin = new Thickness(7, 3, 7, 7) };
        var label = new TextBlock { Text = title, FontSize = 12 };
        row.Children.Add(label);

        var controls = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
        var entry = new TextBox
        {
            Width = 48, MinHeight = 29, MaxLength = 6, Padding = new Thickness(4, 0, 4, 0), TextAlignment = TextAlignment.Center,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12, Margin = new Thickness(8, 0, 0, 0)
        };
        var unit = new TextBlock { Text = units.Trim(), Width = 24, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right, Foreground = (Brush)FindResource("MutedBrush"), FontSize = 11 };
        var slider = new Slider { Minimum = minimum, Maximum = maximum, SmallChange = 1, LargeChange = 5, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(slider, title);
        AutomationProperties.SetName(entry, $"{title} — точное значение");
        DockPanel.SetDock(unit, Dock.Right);
        DockPanel.SetDock(entry, Dock.Right);
        controls.Children.Add(unit);
        controls.Children.Add(entry);
        controls.Children.Add(slider);
        row.Children.Add(controls);
        parent.Children.Add(row);

        void RestoreEntry()
        {
            entry.Tag = null;
            entry.Text = ((int)slider.Value).ToString(CultureInfo.InvariantCulture);
        }

        void CommitEntry()
        {
            if (!int.TryParse(entry.Text.Trim().Replace('−', '-'), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            {
                entry.Tag = "invalid";
                return;
            }

            slider.Value = Math.Clamp(value, minimum, maximum);
            RestoreEntry();
        }

        entry.ToolTip = $"Диапазон {minimum}…{maximum}{units}. Enter применяет значение.";
        entry.GotKeyboardFocus += (_, _) => entry.SelectAll();
        entry.LostKeyboardFocus += (_, _) => { CommitEntry(); RestoreEntry(); };
        entry.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Enter: CommitEntry(); break;
                case Key.Escape: RestoreEntry(); break;
                case Key.Up: slider.Value += 1; break;
                case Key.Down: slider.Value -= 1; break;
                default: return;
            }
            e.Handled = true;
        };
        var menu = new ContextMenu();
        var reset = new MenuItem { Header = "Значение по умолчанию" };
        reset.Click += (_, _) => slider.Value = read(new Reticle());
        menu.Items.Add(reset);
        slider.ContextMenu = menu;
        slider.ValueChanged += (_, _) =>
        {
            RestoreEntry();
            if (!_synchronizing)
                SetReticle(write(_settings.Reticle, (int)slider.Value));
        };
        RestoreEntry();
        _sliders.Add(new SliderBinding(slider, label, entry, unit, read, enabled ?? (_ => true)));
    }

    private void SetReticle(Reticle reticle)
    {
        if (reticle == _settings.Reticle)
        {
            RefreshEditor();
            return;
        }

        RecordReticleChange(_settings.Reticle);
        _settings.Reticle = reticle;
        RefreshEditor();
        _overlay.UpdateReticle();
        ScheduleSave();
    }

    private void RefreshEditor()
    {
        var reticle = _settings.Reticle;
        _synchronizing = true;
        for (var i = 0; i < ShapeButtons.Children.Count; i++)
            ((Button)ShapeButtons.Children[i]).Tag = i == (int)reticle.Shape ? "selected" : null;

        for (var i = 0; i < Palette.Children.Count; i++)
            ((Button)Palette.Children[i]).Tag = Colors[i] == reticle.Color ? "selected" : null;

        RefreshProfileSelection(reticle);
        ShapeValue.Text = ShapeNames[(int)reticle.Shape];
        SizeValue.Text = reticle.Shape switch
        {
            ReticleShape.Dot => $"Точка {reticle.DotSize} px",
            ReticleShape.Ring => $"Диаметр {reticle.Length} px",
            _ => $"Длина {reticle.Length} px  ·  зазор {reticle.Gap} px"
        };
        CanvasPosition.Text = $"X {reticle.OffsetX:+0;-0;0}    Y {reticle.OffsetY:+0;-0;0}";

        foreach (var slider in _sliders)
        {
            slider.Input.Value = slider.Read(reticle);
            slider.Input.IsEnabled = slider.Enabled(reticle);
            slider.Value.IsEnabled = slider.Input.IsEnabled;
            slider.Label.Opacity = slider.Units.Opacity = slider.Input.IsEnabled ? 1 : 0.55;
        }

        var ring = reticle.Shape == ReticleShape.Ring;
        _sliders[0].Label.Text = ring ? "Диаметр" : "Длина";
        AutomationProperties.SetName(_sliders[0].Input, _sliders[0].Label.Text);
        AutomationProperties.SetName(_sliders[0].Value, $"{_sliders[0].Label.Text} — точное значение");
        DotToggle.IsEnabled = reticle.Shape != ReticleShape.Dot;
        DotToggle.Opacity = DotToggle.IsEnabled ? 1 : 0.55;
        DotToggle.IsChecked = reticle.CenterDot || reticle.Shape == ReticleShape.Dot;
        OutlineToggle.IsChecked = reticle.Outline;
        SquareToggle.IsChecked = reticle.SquareDot;
        SquareToggle.IsEnabled = reticle.CenterDot || reticle.Shape == ReticleShape.Dot;
        RoundToggle.IsChecked = reticle.RoundedEnds;
        RoundToggle.IsEnabled = SupportsAngles(reticle);
        VerticalToggle.IsEnabled = SupportsArms(reticle);
        VerticalToggle.IsChecked = reticle.VerticalLength.HasValue;
        VerticalSliders.Visibility = SupportsArms(reticle) && reticle.VerticalLength.HasValue ? Visibility.Visible : Visibility.Collapsed;
        OutlinePalette.IsEnabled = reticle.Outline;
        for (int i = 0; i < OutlineColors.Length; i++)
            ((Button)OutlinePalette.Children[i]).Tag = OutlineColors[i] == reticle.OutlineColor ? "selected" : null;
        SyncHex(HexInput, reticle.Color);
        SyncHex(OutlineHex, reticle.OutlineColor);
        SyncHex(DotHex, reticle.DotColor ?? reticle.Color);
        OutlineHex.IsEnabled = reticle.Outline;
        DotHex.IsEnabled = reticle.CenterDot || reticle.Shape == ReticleShape.Dot;

        RefreshAdvancedReticle(reticle);
        _synchronizing = false;
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        var reticle = _settings.Reticle;
        ZoomLabel.Text = $"{_zoom}×";
        ZoomOut.IsEnabled = _zoom > 1;
        ZoomIn.IsEnabled = _zoom < MaxCanvasZoom;
        var scene = (PreviewScene)Math.Max(0, SceneBox.SelectedIndex);
        GuideButton.IsEnabled = _comparison is null && scene is (PreviewScene.Grid or PreviewScene.Light);
        Preview.Refresh(reticle, scene, _zoom, _settings.CanvasColor);
    }

    private void PreviewChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_synchronizing || !IsInitialized || SceneBox.SelectedIndex < 0)
            return;

        _settings.CanvasScene = SceneBox.SelectedIndex;
        RefreshPreview();
        ScheduleSave();
    }

    private void ZoomOutClick(object sender, RoutedEventArgs e)
    {
        SetCanvasZoom(_zoom - 1);
    }

    private void ZoomInClick(object sender, RoutedEventArgs e)
    {
        SetCanvasZoom(_zoom + 1);
    }

    private void ResetClick(object sender, RoutedEventArgs e)
    {
        _activePresetName = BuiltIns[0].Name;
        SetReticle(new Reticle());
        Notice.Text = "Параметры прицела сброшены.";
    }
    private void DetailChanged(object sender, RoutedEventArgs e)
    {
        if (_synchronizing)
            return;

        var current = _settings.Reticle;
        if (sender == VerticalToggle)
            SetReticle(current with { VerticalLength = VerticalToggle.IsChecked == true ? current.Length : null });
        else if (sender == RoundToggle)
            SetReticle(current with { RoundedEnds = RoundToggle.IsChecked == true });
        else if (sender == SquareToggle)
            SetReticle(current with { SquareDot = SquareToggle.IsChecked == true });
    }

    private void DotChanged(object sender, RoutedEventArgs e)
    {
        if (!_synchronizing)
            SetReticle(_settings.Reticle with { CenterDot = DotToggle.IsChecked == true });
    }

    private void OutlineChanged(object sender, RoutedEventArgs e)
    {
        if (!_synchronizing)
            SetReticle(_settings.Reticle with { Outline = OutlineToggle.IsChecked == true });
    }

    private void HexKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox field)
            return;

        if (e.Key == Key.Enter)
            ApplyHex(field);
        else if (e.Key == Key.Escape)
            SyncHex(field, CurrentHex(field), force: true);
        else
            return;

        e.Handled = true;
    }

    private string CurrentHex(TextBox field) =>
        field == OutlineHex ? _settings.Reticle.OutlineColor :
        field == DotHex ? _settings.Reticle.DotColor ?? _settings.Reticle.Color : _settings.Reticle.Color;

    private void HexLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox field)
            ApplyHex(field);
    }

    private static void SyncHex(TextBox field, string hex, bool force = false)
    {
        if (!force && field.IsKeyboardFocused)
            return;
        field.Text = hex;
        field.Tag = null;
    }

    private void ApplyHex(TextBox field)
    {
        if (!field.IsEnabled || field.Text == CurrentHex(field))
            return;

        var color = Reticle.NormalizeColor(field.Text);
        if (color is null)
        {
            field.Tag = "invalid";
            Notice.Text = "HEX-цвет должен содержать шесть цифр или букв A–F.";
            return;
        }

        var reticle = _settings.Reticle;
        SyncHex(field, color, force: true);
        Notice.Text = "";
        SetReticle(field == OutlineHex ? reticle with { OutlineColor = color } :
            field == DotHex ? reticle with { DotColor = color } : reticle with { Color = color });
    }
}
