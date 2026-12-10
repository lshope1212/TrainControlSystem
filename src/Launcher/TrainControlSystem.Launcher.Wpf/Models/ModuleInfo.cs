using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace TrainControlSystem.Launcher.Wpf.Models;

/// <summary>
/// Describes one independently runnable subsystem application that the launcher
/// can start as a separate operating-system process.
/// </summary>
/// <remarks>
/// This is deliberately a description of an <em>executable</em>, not of a subsystem's
/// domain types. The launcher holds no project reference to the subsystem WPF
/// applications — it only needs to know where their executables land on disk.
/// </remarks>
public class ModuleInfo : INotifyPropertyChanged
{
    private bool _isRunning;
    private bool _isInstalled = true;
    private string? _navigationLabel;

    /// <summary>Display name shown in the launcher UI, e.g. "Train Model".</summary>
    public required string Name { get; init; }

    /// <summary>File name of the built executable, e.g. "TrainModel.Wpf.exe".</summary>
    public required string ExecutableName { get; init; }

    /// <summary>
    /// Project directory relative to the repository root, e.g.
    /// "src/TrainModel/TrainModel.Wpf". Used to locate the module's build output.
    /// </summary>
    public required string ProjectDirectory { get; init; }

    /// <summary>
    /// Short label for the Presentation Mode navigation bar, e.g. "CTC" for the CTC Office. Defaults to
    /// <see cref="Name"/>.
    /// </summary>
    public string NavigationLabel
    {
        get => string.IsNullOrEmpty(_navigationLabel) ? Name : _navigationLabel;
        init => _navigationLabel = value;
    }

    /// <summary>One-line description of the subsystem's role, shown under its name.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>
    /// Command-line arguments passed when the launcher starts the module, e.g. "--no-test-ui"
    /// so the Train Controller opens only its production window during integrated operation.
    /// Empty for modules that need none.
    /// </summary>
    public string Arguments { get; init; } = string.Empty;

    /// <summary>True while a process started by this launcher is still alive.</summary>
    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (_isRunning == value)
            {
                return;
            }

            _isRunning = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Status));
        }
    }

    /// <summary>
    /// True if the module's executable was found (built in the development tree, or installed next to the
    /// launcher). A module left out of a Custom installation is false: it is shown as not installed and is
    /// never launched.
    /// </summary>
    public bool IsInstalled
    {
        get => _isInstalled;
        set
        {
            if (_isInstalled == value)
            {
                return;
            }

            _isInstalled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Status));
        }
    }

    /// <summary>Human-readable status for the UI.</summary>
    public string Status => IsRunning ? "Running" : IsInstalled ? "Stopped" : "Not installed";

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
