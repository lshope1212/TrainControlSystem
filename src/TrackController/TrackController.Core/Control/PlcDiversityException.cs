namespace TrackController.Core.Control;

/// <summary>A channel failed or the two PLC programs disagreed; none of that scan's outputs may be used.</summary>
public sealed class PlcDiversityException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);
