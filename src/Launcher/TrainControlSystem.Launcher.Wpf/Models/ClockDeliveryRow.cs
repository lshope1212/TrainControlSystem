using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace TrainControlSystem.Launcher.Wpf.Models;

/// <summary>
/// Whether one subscribed module is receiving the shared clock's state, as reported by
/// <see cref="Services.SimulationClockHost"/>. Display only.
/// </summary>
public class ClockDeliveryRow : INotifyPropertyChanged
{
    private string _detail;
    private bool _isReceiving;

    public ClockDeliveryRow(string moduleName, string detail)
    {
        ModuleName = moduleName;
        _detail = detail;
    }

    /// <summary>Subscriber name, e.g. "CTC".</summary>
    public string ModuleName { get; }

    /// <summary>Latest delivery detail, e.g. "receiving", "waiting" or "not running".</summary>
    public string Detail
    {
        get => _detail;
        set
        {
            if (_detail == value)
            {
                return;
            }

            _detail = value;
            OnPropertyChanged();
        }
    }

    /// <summary>True while clock updates reach the module.</summary>
    public bool IsReceiving
    {
        get => _isReceiving;
        set
        {
            if (_isReceiving == value)
            {
                return;
            }

            _isReceiving = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
