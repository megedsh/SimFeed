#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace SimFeed.Engine.Coalescing;

public class CoalescingChannel<TKey, TValue>
    where TKey : notnull
{
    private sealed class PendingItem
    {
        public TValue Value { get; }

        public PendingItem(TValue value) => Value = value;
    }

    private readonly ConcurrentDictionary<TKey, PendingItem> m_pendingItems;
    private readonly Channel<TKey>                           m_keys;
    private readonly Func<TValue, TKey>                      m_keySelector;
    private          int                                     m_readerStarted;
    private          int                                     m_completed;
    private          long                                    m_droppedSinceLastReport;
    private          long                                    m_dequeuedSinceLastReport;
    private          long                                    m_lastStatisticsReportTimestamp;
    private          long                                    m_totalDropped;
    private          long                                    m_totalDequeued;
    private          double                                  m_droppedPerSecond;
    private          double                                  m_dequeuedPerSecond;

    public string Name { get; init; }
    public bool StatisticsEnabled { get; init; } = true;
    public TimeSpan StatisticsReportInterval { get; init; } = TimeSpan.FromSeconds(5);
    public Action<TValue> OnItemDropped { get; init; }
    public double DroppedPerSecond => Volatile.Read(ref m_droppedPerSecond);
    public double DequeuedPerSecond => Volatile.Read(ref m_dequeuedPerSecond);

    public CoalescingStatistics Statistics =>
        new(Interlocked.Read(ref m_totalDropped),
            Interlocked.Read(ref m_totalDequeued),
            DroppedPerSecond,
            DequeuedPerSecond);

    public Task Completion => m_keys.Reader.Completion;
    public event Action<CoalescingStatistics> StatisticsReported;

    public CoalescingChannel(Func<TValue, TKey>      keySelector,
                             IEqualityComparer<TKey> comparer = null)
    {
        m_keySelector = keySelector ?? throw new ArgumentNullException(nameof(keySelector));
        m_pendingItems = new ConcurrentDictionary<TKey, PendingItem>(comparer ?? EqualityComparer<TKey>.Default);
        m_lastStatisticsReportTimestamp = DateTime.UtcNow.Ticks;
        m_keys = Channel.CreateUnbounded<TKey>(new UnboundedChannelOptions
        {
            SingleReader = true,
            AllowSynchronousContinuations = false
        });
    }

    public bool TryWrite(TValue item)
    {
        if (item == null)
        {
            throw new ArgumentNullException(nameof(item));
        }

        if (Volatile.Read(ref m_completed) != 0)
        {
            return false;
        }

        TKey key = m_keySelector(item);
        if (key == null)
        {
            throw new ArgumentNullException(nameof(key));
        }

        PendingItem pendingItem = new(item);
        while (true)
        {
            bool tryAdd = m_pendingItems.TryAdd(key, pendingItem);
            if (tryAdd)
            {
                if (m_keys.Writer.TryWrite(key))
                {
                    return true;
                }

                m_pendingItems.TryRemove(key, out _);
                return false;
            }

            if (m_pendingItems.TryGetValue(key, out PendingItem current) &&
                m_pendingItems.TryUpdate(key, pendingItem, current))
            {
                countDroppedItem();
                try
                {
                    OnItemDropped?.Invoke(current.Value);
                }
                catch (Exception)
                {
                }

                return true;
            }
        }
    }

    public async IAsyncEnumerable<TValue> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref m_readerStarted, 1) != 0)
        {
            throw new InvalidOperationException("CoalescingChannel supports a single reader.");
        }

        while (await m_keys.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            while (m_keys.Reader.TryRead(out TKey key))
            {
                if (m_pendingItems.TryRemove(key, out PendingItem item))
                {
                    countDequeuedItem();
                    yield return item.Value;
                }
            }
        }
    }

    public void Complete()
    {
        if (Interlocked.Exchange(ref m_completed, 1) == 0)
        {
            m_keys.Writer.TryComplete();
        }
    }

    private void countDroppedItem()
    {
        if (!StatisticsEnabled)
        {
            return;
        }

        Interlocked.Increment(ref m_totalDropped);
        Interlocked.Increment(ref m_droppedSinceLastReport);
        tryReportStatistics();
    }

    private void countDequeuedItem()
    {
        if (!StatisticsEnabled)
        {
            return;
        }

        Interlocked.Increment(ref m_totalDequeued);
        Interlocked.Increment(ref m_dequeuedSinceLastReport);
        tryReportStatistics();
    }

    private void tryReportStatistics()
    {
        long now = DateTime.UtcNow.Ticks;
        long previousReport = Volatile.Read(ref m_lastStatisticsReportTimestamp);
        long elapsedTicks = now - previousReport;
        if (elapsedTicks < StatisticsReportInterval.Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref m_lastStatisticsReportTimestamp, now, previousReport) != previousReport)
        {
            return;
        }

        long dropped = Interlocked.Exchange(ref m_droppedSinceLastReport,   0);
        long dequeued = Interlocked.Exchange(ref m_dequeuedSinceLastReport, 0);
        double droppedPerSecond = dropped * (double)TimeSpan.TicksPerSecond /
            Math.Max(1, elapsedTicks);
        double dequeuedPerSecond = dequeued * (double)TimeSpan.TicksPerSecond /
            Math.Max(1, elapsedTicks);

        Volatile.Write(ref m_droppedPerSecond,  droppedPerSecond);
        Volatile.Write(ref m_dequeuedPerSecond, dequeuedPerSecond);

        reportStatistics();
    }

    private void reportStatistics()
    {
        Action<CoalescingStatistics> handlers = StatisticsReported;
        if (handlers == null)
        {
            return;
        }

        foreach (Action<CoalescingStatistics> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(Statistics);
            }
            catch (Exception)
            {
            }
        }
    }
}
