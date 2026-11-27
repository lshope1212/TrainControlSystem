namespace CTC.Wpf.ViewModels;

/// <summary>
/// The tabs of the CTC window's bottom dispatcher operations area. Which ones are offered depends on the
/// operating mode (<see cref="MainWindowViewModel.AvailableOperationsTabs"/>); Dispatched Trains is in both.
/// </summary>
public enum OperationsTab
{
    /// <summary>Automatic Mode: build or upload a schedule and queue it.</summary>
    ScheduleBuilder,

    /// <summary>Automatic Mode: queued trains waiting for their departure time.</summary>
    DispatchQueue,

    /// <summary>Manual Mode: configure and immediately dispatch one train.</summary>
    ManualDispatch,

    /// <summary>Both modes: released trains and their Active Movement Plans.</summary>
    DispatchedTrains,
}
