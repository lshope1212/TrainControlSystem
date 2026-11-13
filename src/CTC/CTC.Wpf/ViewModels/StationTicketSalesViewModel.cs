namespace CTC.Wpf.ViewModels;

/// <summary>One station's row in the Line Summary: tickets sold there during the preceding simulation hour.</summary>
public class StationTicketSalesViewModel : ViewModelBase
{
    private int _ticketsPerHour;

    public StationTicketSalesViewModel(string stationName, int ticketsPerHour)
    {
        StationName = stationName;
        _ticketsPerHour = ticketsPerHour;
    }

    public string StationName { get; }

    public int TicketsPerHour
    {
        get => _ticketsPerHour;
        set => SetProperty(ref _ticketsPerHour, value);
    }
}
