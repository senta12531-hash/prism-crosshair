using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Prism;

public partial class MainWindow
{
    private const string LibraryFormat = "prism-library";
    private const int LibraryVersion = 1;
    private const int MaximumLibraryBytes = 16 * 1024 * 1024;
    private sealed record LibraryFile(string Format, int Version, List<Preset> Profiles, List<string> Favorites);

    private IEnumerable<Preset> RecentProfiles()
    {
        var profiles = BuiltIns.Concat(_settings.Presets)
            .GroupBy(preset => preset.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var name in _settings.RecentProfileNames)
            if (profiles.TryGetValue(name, out var preset))
                yield return preset;
    }

    private void RememberProfile(Preset preset)
    {
        var history = _settings.RecentProfileNames;
        if (history.Count > 0 && ProfileNamesEqual(history[0], preset.Name))
            return;

        history.RemoveAll(name => ProfileNamesEqual(name, preset.Name));
        history.Insert(0, preset.Name);
        if (history.Count > 12)
            history.RemoveAt(history.Count - 1);
        ScheduleSave();
    }

    private void LibraryMenu(Button target)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        AddAction(menu, "Сохранить библиотеку в JSON…", ExportLibrary);
        AddAction(menu, "Восстановить из копии…", ImportLibrary);
        menu.IsOpen = true;
    }

    private void ExportLibrary()
    {
        var save = new SaveFileDialog
        {
            Title = "Резервная копия профилей Prism", Filter = ProfileFileFilter,
            FileName = "Prism-профили.json", DefaultExt = ".json", AddExtension = true
        };
        if (save.ShowDialog(this) != true)
            return;

        try
        {
            var backup = new LibraryFile(LibraryFormat, LibraryVersion, _settings.Presets, _settings.FavoriteProfileNames);
            File.WriteAllText(save.FileName, JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
            Notice.Text = "Резервная копия профилей и избранного сохранена.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice.Text = "Не удалось записать резервную копию.";
        }
    }

    private void ImportLibrary()
    {
        var open = new OpenFileDialog { Title = "Восстановление профилей Prism", Filter = ProfileFileFilter, CheckFileExists = true };
        if (open.ShowDialog(this) == true)
            ImportProfileFiles(open.FileNames, expectBackup: true);
    }

    private static bool IsProfilePath(string path) =>
        string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase);

    private void ProfileDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Any(IsProfilePath)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void ProfileDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            ImportProfileFiles(paths.Where(IsProfilePath));
        e.Handled = true;
    }

    private void ImportProfileFiles(IEnumerable<string> paths, bool expectBackup = false)
    {
        int read = 0;
        int added = 0;
        int rejected = 0;
        foreach (var path in paths)
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length > MaximumLibraryBytes)
                    throw new JsonException();
                using var json = JsonDocument.Parse(file);
                var root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new JsonException();

                if (root.TryGetProperty(nameof(LibraryFile.Format), out var format))
                {
                    if (format.ValueKind != JsonValueKind.String || format.GetString() != LibraryFormat ||
                        root.Deserialize<LibraryFile>() is not { Version: LibraryVersion, Profiles: not null, Favorites: not null } backup)
                        throw new JsonException();
                    added += MergeLibrary(backup);
                }
                else
                {
                    if (expectBackup || file.Length > MaximumProfileFileSize ||
                        root.Deserialize<ProfileFile>() is not { Version: ProfileFileVersion, Preset.Reticle: not null } profile ||
                        string.IsNullOrWhiteSpace(profile.Preset.Name))
                        throw new JsonException();

                    var preset = profile.Preset with
                    {
                        Name = UniqueProfileName(profile.Preset.Name),
                        Description = "Импортированный прицел",
                        Reticle = profile.Preset.Reticle.Normalize()
                    };
                    _settings.Presets.Insert(0, preset);
                    added++;
                }
                read++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                rejected++;
            }
        }

        if (read == 0)
        {
            Notice.Text = "Выбери JSON, экспортированный из Prism.";
            return;
        }

        _profileSearch.Clear();
        SetProfileFilter(added > 0 ? ProfileFilter.Custom : ProfileFilter.All);
        _profileScroll.ScrollToTop();
        ScheduleSave();
        Notice.Text = $"Добавлено профилей — {added}. Прочитано файлов — {read}." +
            (rejected == 0 ? "" : $" Пропущено — {rejected}.");
    }

    private int MergeLibrary(LibraryFile backup)
    {
        int added = 0;
        var known = BuiltIns.Concat(_settings.Presets)
            .GroupBy(preset => preset.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var importedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var preset in backup.Profiles)
        {
            if (preset is not { Reticle: not null } || string.IsNullOrWhiteSpace(preset.Name))
                continue;

            var reticle = preset.Reticle.Normalize();
            string originalName = TrimProfileName(preset.Name.Trim(), ProfileNameLength);
            string name = originalName;
            int suffixNumber = 2;
            while (known.TryGetValue(name, out var existing) && existing.Reticle != reticle)
            {
                var suffix = $" ({suffixNumber++})";
                name = TrimProfileName(originalName, ProfileNameLength - suffix.Length) + suffix;
            }
            importedNames[preset.Name] = name;
            if (!known.ContainsKey(name))
            {
                var normalized = new Preset(name, "Профиль из резервной копии", reticle);
                _settings.Presets.Add(normalized);
                known[name] = normalized;
                added++;
            }
        }

        var favorites = new HashSet<string>(_settings.FavoriteProfileNames, StringComparer.OrdinalIgnoreCase);
        foreach (var original in backup.Favorites)
        {
            if (string.IsNullOrWhiteSpace(original))
                continue;
            var name = importedNames.GetValueOrDefault(original, original);
            if (known.ContainsKey(name) && favorites.Add(name))
                _settings.FavoriteProfileNames.Add(name);
        }
        return added;
    }
}
