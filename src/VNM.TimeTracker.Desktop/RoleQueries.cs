using VNM.TimeTracker.Domain;

namespace VNM.TimeTracker.Desktop;

public sealed record OrderHours(Order Order, decimal TotalHours);
