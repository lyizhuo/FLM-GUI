using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FlmGui.App.Services;

public enum ToastKind
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed record ToastMessage(string Title, string? Detail, ToastKind Kind);

/// <summary>
/// Surfaces short-lived, non-blocking notifications to the shell.
/// </summary>
public interface INotificationService
{
    event EventHandler<ToastMessage>? Raised;

    void Info(string title, string? detail = null);

    void Success(string title, string? detail = null);

    void Warning(string title, string? detail = null);

    void Error(string title, string? detail = null);
}

public sealed class NotificationService : INotificationService
{
    public event EventHandler<ToastMessage>? Raised;

    public void Info(string title, string? detail = null) => Raise(title, detail, ToastKind.Info);

    public void Success(string title, string? detail = null) => Raise(title, detail, ToastKind.Success);

    public void Warning(string title, string? detail = null) => Raise(title, detail, ToastKind.Warning);

    public void Error(string title, string? detail = null) => Raise(title, detail, ToastKind.Error);

    private void Raise(string title, string? detail, ToastKind kind) =>
        Raised?.Invoke(this, new ToastMessage(title, detail, kind));
}

/// <summary>
/// Application preferences that outlive a window but live under the user's profile.
/// </summary>
public sealed partial class AppSettings : ObservableObject
{
    /// <summary>Closing the window hides it to the tray instead of exiting.</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>
    /// Last normal window size in DIPs. Zero means the built-in default; a
    /// stored size larger than the current work area is ignored on startup.
    /// </summary>
    public double WindowWidth { get; set; }

    public double WindowHeight { get; set; }

    public bool ThemeDark { get; set; }

    /// <summary>Pull through ModelScope instead of HuggingFace.</summary>
    public bool UseModelScope { get; set; }

    /// <summary>Run a FLM Core update check in the background after launch.</summary>
    public bool CheckForUpdatesOnStart { get; set; } = true;

    /// <summary>
    /// Optional transcription export directory. Empty means ask on each export.
    /// </summary>
    public string TranscriptionOutputDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Where audio conversion writes its temporary WAV files. Empty uses
    /// <c>%TEMP%\FlmGui\audio</c>.
    /// </summary>
    public string AudioConversionDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Keep the converted WAV after the transcription request. Off by default:
    /// the file is deleted as soon as the request ends.
    /// </summary>
    public bool KeepConvertedAudio { get; set; }

    /// <summary>Stop the local server while the FLM Core installer runs.</summary>
    public bool StopServerBeforeUpdate { get; set; } = true;
}

public interface IAppSettingsStore
{
    AppSettings Load();

    void Save(AppSettings settings);
}

/// <summary>
/// Persists <see cref="AppSettings"/> as JSON under
/// <c>%LOCALAPPDATA%\FlmGui\settings.json</c>.
/// </summary>
public sealed class AppSettingsStore : IAppSettingsStore
{
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FlmGui");

    private static readonly string FilePath = Path.Combine(DirectoryPath, "settings.json");

    // Earlier builds were called FLM Console and stored settings here. Keep
    // reading that file until the user saves something under the new path, so
    // the rename does not reset the existing preferences.
    private static readonly string LegacyFilePath = Path.Combine(
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FlmConsole"),
        "settings.json");

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
    };

    public AppSettings Load()
    {
        try
        {
            var path = File.Exists(FilePath) || !File.Exists(LegacyFilePath) ? FilePath : LegacyFilePath;
            if (!File.Exists(path))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(path);
            return System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            // A corrupt or unreadable settings file must not stop the app.
            return new AppSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        string? tempPath = null;
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var json = System.Text.Json.JsonSerializer.Serialize(settings, JsonOptions);

            // Write a sibling temp file and replace atomically: a crash or power
            // loss mid-write must never leave a truncated settings.json, which
            // Load would treat as corrupt and silently reset to defaults.
            tempPath = Path.Combine(DirectoryPath, $"settings.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, FilePath, overwrite: true);
            tempPath = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Saving preferences is best-effort.
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
