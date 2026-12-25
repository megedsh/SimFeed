#nullable disable
namespace SimFeed.Engine.Coalescing;

public readonly struct CoalescingStatistics
{
    public long TotalDropped { get; }
    public long TotalDequeued { get; }
    public double DroppedPerSecond { get; }
    public double DequeuedPerSecond { get; }

    public CoalescingStatistics(long   totalDropped,
                                long   totalDequeued,
                                double droppedPerSecond,
                                double dequeuedPerSecond)
    {
        TotalDropped = totalDropped;
        TotalDequeued = totalDequeued;
        DroppedPerSecond = droppedPerSecond;
        DequeuedPerSecond = dequeuedPerSecond;
    }
}

