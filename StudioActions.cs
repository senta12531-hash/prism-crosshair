using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Prism;

public partial class MainWindow
{
    private sealed record StudioCommand(string Target, string Category, Action Execute)
    {
        public string Display => $"{Target}  ·  {Category}";
    }

    private static void AddAction(ContextMenu menu, string label, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = label, IsEnabled = enabled };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void CheckpointMenuClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = CheckpointButton };
        AddAction(menu, "Сохранить контрольный снимок", SaveCheckpoint);
        AddAction(menu, "Восстановить снимок", RestoreCheckpoint, _settings.Checkpoint is not null);
        AddAction(menu, "Сравнить со снимком", CompareCheckpoint, _settings.Checkpoint is not null);
        AddAction(menu, "Удалить контрольный снимок", ClearCheckpoint, _settings.Checkpoint is not null);
        menu.IsOpen = true;
    }

    private void SaveCheckpoint()
    {
        _settings.Checkpoint = _settings.Reticle;
        UpdateCheckpointButton();
        ScheduleSave();
        Notice.Text = "Контрольный снимок сохранён.";
    }

    private void RestoreCheckpoint()
    {
        if (_settings.Checkpoint is not { } checkpoint)
            return;

        SetReticle(checkpoint);
        Notice.Text = "Прицел восстановлен из контрольного снимка.";
    }

    private void CompareCheckpoint()
    {
        if (_settings.Checkpoint is not { } checkpoint)
            return;

        _comparison = checkpoint;
        SetCanvasMoveMode(false);
        UpdateDisplayOptions();
        Notice.Text = "Слева контрольный снимок. Справа текущий прицел.";
    }

    private void ClearCheckpoint()
    {
        if (_comparison == _settings.Checkpoint)
        {
            _comparison = null;
            UpdateDisplayOptions();
        }
        _settings.Checkpoint = null;
        UpdateCheckpointButton();
        ScheduleSave();
        Notice.Text = "Контрольный снимок удалён.";
    }

    private void UpdateCheckpointButton()
    {
        bool saved = _settings.Checkpoint is not null;
        CheckpointButton.Tag = saved ? "selected" : null;
        AutomationProperties.SetItemStatus(CheckpointButton, saved ? "Снимок сохранён" : "Снимок отсутствует");
    }

    private void CommandPaletteClick(object sender, RoutedEventArgs e) => ShowCommandPalette();

    private void ShowCommandPalette()
    {
        var commands = new List<StudioCommand>();
        void Command(string name, string section, Action action) => commands.Add(new StudioCommand(name, section, action));
        void Edit(string name, Action action) => Command(name, "Редактор", () =>
        {
            ShowPage(EditorPanel, EditorTab);
            action();
        });

        Edit("Вписать прицел в холст", () => FitClick(this, new RoutedEventArgs()));
        Edit("Вернуть прицел в центр", () => SetPosition(0, 0));
        Edit("Сохранить контрольный снимок", SaveCheckpoint);
        if (_settings.Checkpoint is not null)
        {
            Edit("Восстановить снимок", RestoreCheckpoint);
            Edit("Сравнить со снимком", CompareCheckpoint);
        }
        Edit("Вставить прицел из буфера", PasteReticle);
        Edit("Копировать изображение PNG", CopyReticlePng);
        Edit("Экспортировать прицел в PNG", () => ExportReticlePng());
        Command("Показать профили", "Навигация", () => ShowPage(ProfilesPanel, ProfilesTab));
        Command("Открыть настройки", "Навигация", () => ShowPage(SettingsPanel, SettingsTab));
        Command("Создать резервную копию", "Профили", ExportLibrary);
        var profiles = BuiltIns.Concat(_settings.Presets);
        foreach (var profile in profiles)
            Command($"Загрузить «{profile.Name}»", $"Профиль {ProfileShape(profile)}", () => ApplyPreset(profile));

        var window = CreateProfileDialog("Команды Prism", out var content);
        window.Width = 525;
        var input = new TextBox { MinHeight = 38, Margin = new Thickness(0, 0, 0, 11) };
        AutomationProperties.SetName(input, "Поиск команды или профиля");
        var results = new ListBox
        {
            Height = 282, Background = (Brush)FindResource("InsetBrush"), Foreground = (Brush)FindResource("TextBrush"),
            BorderThickness = new Thickness(0), DisplayMemberPath = nameof(StudioCommand.Display)
        };
        results.ItemContainerStyle = (Style)FindResource("CommandResult");
        AutomationProperties.SetName(results, "Команды и профили");
        var message = ProfileText("↓ ↑ выбрать  ·  Enter открыть  ·  Esc закрыть", 12, "MutedBrush");
        message.Margin = new Thickness(0, 9, 0, 0);
        content.Children.Add(input);
        content.Children.Add(results);
        content.Children.Add(message);

        void Refresh()
        {
            var terms = input.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var matches = commands.Where(command => terms.All(term => CultureInfo.CurrentCulture.CompareInfo
                .IndexOf(command.Display, term, CompareOptions.IgnoreCase) >= 0)).ToArray();
            results.ItemsSource = matches;
            results.SelectedIndex = matches.Length > 0 ? 0 : -1;
            message.Text = matches.Length > 0 ? "↓ ↑ выбрать  ·  Enter открыть  ·  Esc закрыть" : "Команды не найдены.";
        }

        StudioCommand? selected = null;
        void Confirm()
        {
            if (results.SelectedItem is StudioCommand command)
            {
                selected = command;
                window.DialogResult = true;
            }
        }
        window.PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Escape: window.DialogResult = false; break;
                case Key.Enter: Confirm(); break;
                case Key.Down:
                case Key.Up:
                    if (results.Items.Count != 0)
                    {
                        results.SelectedIndex = Math.Clamp(results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, results.Items.Count - 1);
                        results.ScrollIntoView(results.SelectedItem);
                    }
                    break;
                default: return;
            }
            e.Handled = true;
        };
        input.TextChanged += (_, _) => Refresh();
        results.MouseDoubleClick += (_, _) => Confirm();
        window.Loaded += (_, _) => input.Focus();
        Refresh();
        if (window.ShowDialog() == true)
            selected?.Execute();
    }
}
