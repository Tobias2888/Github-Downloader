using GithubDownloader.Core.Configuration;
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia.Controls;
using GithubDownloader.Core;
using LoggerLib;

namespace GithubDownloader.Desktop.Models;

public class AppSettings
{
    private static string _appSettingsFilePath = Path.Join(FileManager.AppdataPath, "appsettings.json");
    
    public WindowState WindowState { get; set; } = WindowState.Maximized;
    public NotificationSettings Notifications { get; set; } = new();

    /// <summary>The settings all interfaces share; stored in their own file.</summary>
    [JsonIgnore]
    public SharedSettings Shared { get; set; } = new();
    
    public static AppSettings Load(bool writeLogs = true)
    {
        if (writeLogs) Logger.LogI("Loading application settings");
        try
        {
            // Before anything can save this file without the shared settings that older versions kept in it.
            SharedSettings shared = SharedSettings.Load();
            if (File.Exists(_appSettingsFilePath))
            {
                string jsonString = File.ReadAllText(_appSettingsFilePath);
                AppSettings settings = JsonSerializer.Deserialize<AppSettings>(jsonString) ?? new();
                settings.Notifications ??= new();
                settings.Shared = shared;
                if (writeLogs) Logger.LogI("Application settings loaded");
                return settings;
            }

            if (writeLogs) Logger.LogI("Using default application settings");
            return new() { Shared = shared };
        }
        catch (Exception exception)
        {
            if (writeLogs) Logger.LogE($"Application settings load failed ({exception.GetType().Name})");
            throw;
        }
    }

    public void Save()
    {
        _ = Logger.LogD("Saving application settings");
        try
        {
            string jsonString = JsonSerializer.Serialize(this, new JsonSerializerOptions
            {
                WriteIndented = true
            });
            Directory.CreateDirectory(FileManager.AppdataPath);
            AtomicFile.WriteAllText(_appSettingsFilePath, jsonString);
            _ = Logger.LogD("Application settings saved");
        }
        catch (Exception exception)
        {
            _ = Logger.LogE($"Application settings save failed ({exception.GetType().Name})");
            throw;
        }
    }
}
