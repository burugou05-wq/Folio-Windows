using System.Text.Json;
using Folio.Core.Models;

namespace Folio.Windows.Helpers;

public enum ThemePreference
{
    System,
    Light,
    Dark
}

public sealed class UiSettings
{
    public bool SidebarOpen { get; set; } = true;
    public bool LibraryExpanded { get; set; } = true;
    public bool KindExpanded { get; set; } = true;
    public bool SeriesExpanded { get; set; } = true;
    public bool CharactersExpanded { get; set; } = true;
    public bool ArtistsExpanded { get; set; } = true;
    public bool TagsExpanded { get; set; } = true;
    public double ThumbnailSize { get; set; } = 200;
    public bool AutoCheckUpdatesOnLaunch { get; set; } = true;
    public ThemePreference Theme { get; set; } = ThemePreference.System;
    public ViewerLayoutMode ViewerLayoutMode { get; set; } = ViewerLayoutMode.SinglePage;
    public bool InspectorVisible { get; set; } = true;
}

public sealed class UiSettingsService
{
    private readonly string _settingsPath;
    public UiSettings Current { get; private set; }

    public UiSettingsService(string rootDirectory)
    {
        _settingsPath = Path.Combine(rootDirectory, "ui-settings.json");
        Current = Load();
    }

    private UiSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                return JsonSerializer.Deserialize<UiSettings>(json, FolioDateCodec.SyncJsonOptions) ?? new UiSettings();
            }
        }
        catch { }
        return new UiSettings();
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(Current, FolioDateCodec.SyncJsonOptions);
            File.WriteAllText(_settingsPath, json);
        }
        catch { }
    }
}
