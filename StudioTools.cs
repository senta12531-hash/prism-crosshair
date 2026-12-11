using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Prism;

public partial class MainWindow
{
    private const int MaxCanvasZoom = Settings.MaximumCanvasZoom;
    private readonly List<InspectorItem> _inspectorItems = new();
    private Button? _firstSearchResult;
    private bool _canMoveOnCanvas;
    private Point _canvasStart;
    private int _canvasStartX;
    private int _canvasStartY;
    private bool? _canvasLockHorizontal;

    private sealed record InspectorItem(Button Tab, Control Target, Func<string> Name);
    private sealed record ColorDialogOwner(IntPtr Handle) : Forms.IWin32Window;

    private void StudioSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || InspectorColumn is null)
            return;

        InspectorColumn.Width = new GridLength(e.NewSize.Width < 1150 ? 324 : 363);
    }

    private void ConfigureInspector()
    {
        foreach (var (tab, panel) in _tuningGroups)
            IndexInspector(tab, panel);
    }

    private void IndexInspector(Button tab, object element)
    {
        if (element is Slider slider)
        {
            var field = _sliders.First(item => item.Input == slider);
            _inspectorItems.Add(new InspectorItem(tab, field.Value, () => field.Label.Text));
            return;
        }

        if (element is CheckBox toggle && toggle.Content is string title)
            _inspectorItems.Add(new InspectorItem(tab, toggle, () => title));
        else if (element is TextBox input &&
            (input == HexInput || input == OutlineHex || input == DotHex))
            _inspectorItems.Add(new InspectorItem(tab, input, () => AutomationProperties.GetName(input)));

        if (element is DependencyObject node)
            foreach (var child in LogicalTreeHelper.GetChildren(node))
                IndexInspector(tab, child);
    }

    private void InspectorSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (InspectorResults is null)
            return;

        string query = InspectorSearch.Text.Trim();
        InspectorPlaceholder.Visibility = InspectorSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        InspectorResults.Children.Clear();
        _firstSearchResult = null;
        InspectorTabs.Visibility = query.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        InspectorResults.Visibility = query.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        var active = _activeTuning;
        SelectTuning(query.Length == 0 ? active ?? SizeTool : null);
        _activeTuning = active ?? SizeTool;
        if (query.Length == 0)
            return;

        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var item in _inspectorItems)
        {
            string tab = (string)item.Tab.Content;
            string name = item.Name();
            string searchable = $"{tab} {name}";
            if (!words.All(word => CultureInfo.CurrentCulture.CompareInfo.IndexOf(searchable, word, CompareOptions.IgnoreCase) >= 0))
                continue;

            var result = new Button
            {
                Content = $"{name}   ·   {tab}", HorizontalContentAlignment = HorizontalAlignment.Left,
                MinHeight = 38, Margin = new Thickness(0, 0, 0, 5)
            };
            result.Click += (_, _) => OpenInspectorResult(item);
            _firstSearchResult ??= result;
            InspectorResults.Children.Add(result);
        }

        if (_firstSearchResult is null)
            InspectorResults.Children.Add(new TextBlock
            {
                Text = "Настройки не найдены.", Margin = new Thickness(6, 10, 0, 0),
                Foreground = (Brush)FindResource("MutedBrush")
            });
        InspectorScroll.ScrollToTop();
    }

    private void InspectorSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _firstSearchResult is { } result)
            result.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else if (e.Key == Key.Escape)
            InspectorSearch.Clear();
        else if (e.Key == Key.Down && _firstSearchResult is { } first)
            first.Focus();
        else
            return;

        e.Handled = true;
    }

    private void FocusInspectorSearch(object sender, RoutedEventArgs e)
    {
        InspectorSearch.Focus();
        InspectorSearch.SelectAll();
    }

    private void OpenInspectorResult(InspectorItem item)
    {
        InspectorSearch.Clear();
        SelectTuning(item.Tab);
        // Some values appear only when their parent toggle is on.
        UpdateLayout();
        if (item.Target.IsVisible && item.Target.IsEnabled)
        {
            item.Target.Focus();
            item.Target.BringIntoView();
        }
        else
        {
            item.Tab.Focus();
            item.Target.BringIntoView();
            Notice.Text = "Этот параметр зависит от выбранной формы или переключателя в разделе.";
        }
    }

    private void SetCanvasZoom(int zoom)
    {
        _zoom = Math.Clamp(zoom, 1, MaxCanvasZoom);
        _settings.CanvasZoom = _zoom;
        RefreshPreview();
        ScheduleSave();
    }

    private void MoveClick(object sender, RoutedEventArgs e)
    {
        SetCanvasMoveMode(!_canMoveOnCanvas);
        if (_canMoveOnCanvas)
        {
            _comparison = null;
            UpdateDisplayOptions();
            Preview.Focus();
            Notice.Text = "При перетаскивании Shift привязывает к 5 px, Ctrl удерживает выбранную ось.";
        }
    }

    private void SetCanvasMoveMode(bool enabled)
    {
        _canMoveOnCanvas = enabled;
        MoveButton.Tag = enabled ? "selected" : null;
        AutomationProperties.SetItemStatus(MoveButton, enabled ? "Включено" : "Выключено");
        Preview.Cursor = enabled ? Cursors.SizeAll : Cursors.Arrow;
    }

    private void CanvasDown(object sender, MouseButtonEventArgs e)
    {
        Preview.Focus();
        if (!_canMoveOnCanvas || _comparison is not null || !Preview.CaptureMouse())
            return;

        _canvasStart = e.GetPosition(Preview);
        _canvasStartX = _settings.Reticle.OffsetX;
        _canvasStartY = _settings.Reticle.OffsetY;
        _canvasLockHorizontal = null;
        e.Handled = true;
    }

    private void CanvasMove(object sender, MouseEventArgs e)
    {
        if (!Preview.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed)
            return;

        var delta = e.GetPosition(Preview) - _canvasStart;
        var dpi = VisualTreeHelper.GetDpi(Preview);
        int dx = (int)Math.Round(delta.X * dpi.DpiScaleX / _zoom);
        int dy = (int)Math.Round(delta.Y * dpi.DpiScaleY / _zoom);
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            _canvasLockHorizontal = null;
        else if (dx != 0 || dy != 0)
            _canvasLockHorizontal ??= Math.Abs(dx) >= Math.Abs(dy);
        bool lockY = _canvasLockHorizontal == true;
        bool lockX = _canvasLockHorizontal == false;
        int x = lockX ? _canvasStartX : _canvasStartX + dx;
        int y = lockY ? _canvasStartY : _canvasStartY + dy;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            if (!lockX) x = 5 * (int)Math.Round(x / 5.0);
            if (!lockY) y = 5 * (int)Math.Round(y / 5.0);
        }
        SetPosition(x, y);
    }

    private void CanvasUp(object sender, MouseButtonEventArgs e)
    {
        if (Preview.IsMouseCaptured)
            Preview.ReleaseMouseCapture();
    }

    private void CanvasCaptureLost(object sender, MouseEventArgs e)
    {
        if (_historyDrag == Preview)
            _historyDrag = null;
    }

    private void CanvasKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.C or Key.V)
        {
            if (e.Key == Key.C)
                CopyReticle();
            else
                PasteReticle();
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus or Key.Home)
        {
            if (e.Key == Key.Home)
                FitClick(sender, e);
            else
                SetCanvasZoom(_zoom + (e.Key is Key.Add or Key.OemPlus ? 1 : -1));
            e.Handled = true;
            return;
        }

        if (!_canMoveOnCanvas || _comparison is not null)
            return;

        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        var offsets = e.Key switch
        {
            Key.Up => (X: 0, Y: -step), Key.Down => (X: 0, Y: step),
            Key.Left => (X: -step, Y: 0), Key.Right => (X: step, Y: 0),
            _ => (X: 0, Y: 0)
        };
        if (offsets == (0, 0))
            return;

        SetPosition(_settings.Reticle.OffsetX + offsets.X, _settings.Reticle.OffsetY + offsets.Y);
        e.Handled = true;
    }

    private void SetPosition(int x, int y)
    {
        var reticle = _settings.Reticle;
        var moved = reticle with { OffsetX = Math.Clamp(x, -100, 100), OffsetY = Math.Clamp(y, -100, 100) };
        if (moved != reticle)
            SetReticle(moved);
    }

    private void CenterClick(object sender, RoutedEventArgs e) => SetPosition(0, 0);

    private void CanvasWheel(object sender, MouseWheelEventArgs e)
    {
        if (Preview.IsMouseCaptured)
            return;

        SetCanvasZoom(_zoom + Math.Sign(e.Delta));
        e.Handled = true;
    }

    private void FitClick(object sender, RoutedEventArgs e)
    {
        var extent = CanvasExtent(_settings.Reticle);
        if (_comparison is { } previous)
        {
            var earlier = CanvasExtent(previous);
            extent = new Size(Math.Max(extent.Width, earlier.Width), Math.Max(extent.Height, earlier.Height));
        }

        var dpi = VisualTreeHelper.GetDpi(Preview);
        var width = Preview.ActualWidth * dpi.DpiScaleX / (_comparison is null ? 1 : 2);
        var height = Preview.ActualHeight * dpi.DpiScaleY;
        int zoom = (int)Math.Floor(Math.Min(width * 0.39 / extent.Width, height * 0.38 / extent.Height));
        SetCanvasZoom(zoom);
    }

    private static Size CanvasExtent(Reticle reticle)
    {
        var drawing = DrawReticleImage(reticle);
        var bounds = drawing.Bounds;
        if (bounds.IsEmpty)
            return new Size(1, 1);

        return new Size(Math.Max(1, Math.Max(Math.Abs(bounds.Left + reticle.OffsetX), Math.Abs(bounds.Right + reticle.OffsetX))),
            Math.Max(1, Math.Max(Math.Abs(bounds.Top + reticle.OffsetY), Math.Abs(bounds.Bottom + reticle.OffsetY))));
    }

    private void BackgroundClick(object sender, RoutedEventArgs e)
    {
        using var picker = new Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.ColorTranslator.FromHtml(_settings.CanvasColor)
        };
        if (picker.ShowDialog(new ColorDialogOwner(new WindowInteropHelper(this).Handle)) != Forms.DialogResult.OK)
            return;

        _settings.CanvasColor = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
        SceneBox.SelectedIndex = (int)PreviewScene.Custom;
        RefreshPreview();
        ScheduleSave();
    }

    private void OpenTransferMenu(object sender, RoutedEventArgs e)
    {
        var origin = (Button)sender;
        var menu = new ContextMenu { PlacementTarget = origin };
        var copy = new MenuItem { Header = "Копировать прицел в буфер", InputGestureText = "Ctrl+C на холсте" };
        var paste = new MenuItem { Header = "Вставить прицел из буфера", InputGestureText = "Ctrl+V на холсте" };
        var png = new MenuItem { Header = "Экспорт прицела в PNG…" };
        copy.Click += (_, _) => CopyReticle();
        paste.Click += (_, _) => PasteReticle();
        png.Click += (_, _) => ExportReticlePng();
        menu.Items.Add(copy);
        menu.Items.Add(paste);
        menu.Items.Add(png);
        AddAction(menu, "Экспорт PNG в 2×…", () => ExportReticlePng(2));
        AddAction(menu, "Экспорт PNG в 4×…", () => ExportReticlePng(4));
        AddAction(menu, "Экспорт PNG в 8×…", () => ExportReticlePng(8));
        AddAction(menu, "Копировать изображение PNG", CopyReticlePng);
        menu.IsOpen = true;
    }

    private void CopyReticle()
    {
        var preset = new Preset("Прицел Prism", "Скопированный прицел", _settings.Reticle);
        try
        {
            Clipboard.SetText(JsonSerializer.Serialize(new ProfileFile(ProfileFileVersion, preset)));
            Notice.Text = "Прицел скопирован. Его можно вставить в другом окне Prism.";
        }
        catch (ExternalException)
        {
            Notice.Text = "Не удалось записать прицел в буфер обмена.";
        }
    }

    private void PasteReticle()
    {
        try
        {
            string json = Clipboard.GetText();
            if (json.Length == 0 || json.Length > MaximumProfileFileSize ||
                JsonSerializer.Deserialize<ProfileFile>(json) is not { Version: ProfileFileVersion, Preset.Reticle: not null } data)
            {
                Notice.Text = "В буфере обмена нет прицела Prism.";
                return;
            }

            SetReticle(data.Preset.Reticle.Normalize());
            Notice.Text = "Прицел вставлен. Прежние параметры можно вернуть через Ctrl + Z.";
        }
        catch (Exception ex) when (ex is ExternalException or JsonException)
        {
            Notice.Text = "Не удалось прочитать прицел из буфера обмена.";
        }
    }

    private void ExportReticlePng(int scale = 1)
    {
        var drawing = DrawReticleImage(_settings.Reticle);
        var bounds = drawing.Bounds;
        if (bounds.IsEmpty)
        {
            Notice.Text = "Покажи хотя бы один элемент прицела, чтобы экспортировать PNG.";
            return;
        }

        var save = new SaveFileDialog
        {
            Title = "Экспорт прицела Prism",
            Filter = "Изображение PNG (*.png)|*.png",
            FileName = "Prism.png",
            OverwritePrompt = true
        };
        if (save.ShowDialog(this) != true)
            return;

        try
        {
            using var file = File.Create(save.FileName);
            EncodeReticle(RenderReticleBitmap(drawing, scale), file);
            Notice.Text = "PNG с прозрачным фоном сохранён.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice.Text = "Не удалось сохранить PNG.";
        }
    }

    private void CopyReticlePng()
    {
        var drawing = DrawReticleImage(_settings.Reticle);
        if (drawing.Bounds.IsEmpty)
        {
            Notice.Text = "Покажи хотя бы один элемент прицела.";
            return;
        }

        try
        {
            var bitmap = RenderReticleBitmap(drawing, 1);
            using var png = new MemoryStream();
            EncodeReticle(bitmap, png);
            png.Position = 0;
            var data = new DataObject();
            data.SetImage(bitmap);
            data.SetData("PNG", png);
            Clipboard.SetDataObject(data, copy: true);
            Notice.Text = "Изображение прицела скопировано.";
        }
        catch (ExternalException)
        {
            Notice.Text = "Не удалось записать изображение в буфер обмена.";
        }
    }

    private static void EncodeReticle(BitmapSource bitmap, Stream stream)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
    }

    private static BitmapSource RenderReticleBitmap(DrawingGroup drawing, int scale)
    {
        var bounds = drawing.Bounds;
        int width = ((int)Math.Ceiling(Math.Max(Math.Abs(bounds.Left), Math.Abs(bounds.Right))) + 2) * scale;
        int height = ((int)Math.Ceiling(Math.Max(Math.Abs(bounds.Top), Math.Abs(bounds.Bottom))) + 2) * scale;
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new TranslateTransform(width, height));
            context.PushTransform(new ScaleTransform(scale, scale));
            context.DrawDrawing(drawing);
            context.Pop();
            context.Pop();
        }

        var bitmap = new RenderTargetBitmap(width * 2, height * 2, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static DrawingGroup DrawReticleImage(Reticle reticle)
    {
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
            ReticleDrawing.Draw(context, reticle, new Point(), 1, 1);
        return drawing;
    }
}
