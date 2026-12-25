#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace SimFeed.Engine.Coalescing
{
    public sealed class PartitionedCoalescingProcessor<TKey, TValue> : IAsyncDisposable
        where TKey : notnull
    {
        private readonly Func<TValue, Task> m_asyncSink;

        private readonly Action<TValue>                    m_sink;
        private readonly object                            m_initializationLock = new();
        private          Func<TValue, TKey>                m_keySelector;
        private          Func<TKey, int>                   m_workerSelector;
        private          IEqualityComparer<TKey>           m_keyComparer;
        private          CoalescingChannel<TKey, TValue>[] m_channels;
        private          Task[]                            m_workers;
        private          Task                              m_completion;
        private          int                               m_completed;
        private          long                              m_nextStatisticsReportTimestamp;

        public int NumberOfWorkers { get; private set; }
        public string Name { get; }
        public bool StatisticsEnabled { get; init; } = true;
        public TimeSpan StatisticsReportInterval { get; init; } = TimeSpan.FromSeconds(5);
        public Action<TValue> OnItemDropped { get; init; }
        public event Action<CoalescingStatistics> StatisticsReported;

        public Task Completion
        {
            get
            {
                ensureInitialized();
                return m_completion;
            }
        }

        public CoalescingChannel<TKey, TValue>[] Channels
        {
            get
            {
                ensureInitialized();
                return m_channels;
            }
        }
        public CoalescingStatistics Statistics
        {
            get
            {
                ensureInitialized();
                long totalDropped = 0;
                long totalDequeued = 0;
                double droppedPerSecond = 0;
                double dequeuedPerSecond = 0;
                foreach (CoalescingChannel<TKey, TValue> channel in m_channels)
                {
                    CoalescingStatistics statistics = channel.Statistics;
                    totalDropped += statistics.TotalDropped;
                    totalDequeued += statistics.TotalDequeued;
                    droppedPerSecond += statistics.DroppedPerSecond;
                    dequeuedPerSecond += statistics.DequeuedPerSecond;
                }

                return new CoalescingStatistics(totalDropped,
                                                totalDequeued,
                                                droppedPerSecond,
                                                dequeuedPerSecond);
            }
        }

        public PartitionedCoalescingProcessor(string                  name,
                                              int                     numberOfWorkers,
                                              Func<TValue, TKey>      keySelector,
                                              Func<TValue, Task>      sink,
                                              IEqualityComparer<TKey> keyComparer    = null,
                                              Func<TKey, int>         workerSelector = null)
        {
            Name = name;
            m_asyncSink = sink;
            if (sink == null)
            {
                throw new ArgumentNullException(nameof(sink));
            }

            init(numberOfWorkers, keySelector, keyComparer, workerSelector);
        }

        public PartitionedCoalescingProcessor(string                  name,
                                              int                     numberOfWorkers,
                                              Func<TValue, TKey>      keySelector,
                                              Action<TValue>          sink,
                                              IEqualityComparer<TKey> keyComparer    = null,
                                              Func<TKey, int>         workerSelector = null)
        {
            Name = name;
            m_sink = sink;
            if (sink == null)
            {
                throw new ArgumentNullException(nameof(sink));
            }

            init(numberOfWorkers, keySelector, keyComparer, workerSelector);
        }

        private void init(int                     numberOfWorkers,
                          Func<TValue, TKey>      keySelector,
                          IEqualityComparer<TKey> keyComparer,
                          Func<TKey, int>         workerSelector)
        {
            if (numberOfWorkers <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(numberOfWorkers), numberOfWorkers, "Number of workers must be positive.");
            }

            NumberOfWorkers = numberOfWorkers;
            m_keySelector = keySelector ?? throw new ArgumentNullException(nameof(keySelector));
            m_keyComparer = keyComparer ?? EqualityComparer<TKey>.Default;
            m_workerSelector = workerSelector ?? (key => positiveHash(key) % NumberOfWorkers);
        }

        private void ensureInitialized()
        {
            if (Volatile.Read(ref m_channels) != null)
            {
                return;
            }

            lock(m_initializationLock)
            {
                if (m_channels != null)
                {
                    return;
                }

                CoalescingChannel<TKey, TValue>[] channels = new CoalescingChannel<TKey, TValue>[NumberOfWorkers];
                Task[] workers = new Task[NumberOfWorkers];

                for (int workerIndex = 0; workerIndex < NumberOfWorkers; workerIndex++)
                {
                    CoalescingChannel<TKey, TValue> channel = new(m_keySelector, m_keyComparer)
                    {
                        Name = $"{Name ?? typeof(TValue).Name}-Worker-{workerIndex}",
                        StatisticsEnabled = StatisticsEnabled,
                        StatisticsReportInterval = StatisticsReportInterval,
                        OnItemDropped = onItemDroppedFromChannel
                    };

                    channel.StatisticsReported += onStatisticsReported;
                    channels[workerIndex] = channel;
                    workers[workerIndex] = m_asyncSink != null
                        ? consumeAsync(channel, workerIndex)
                        : consume(channel, workerIndex);
                }

                m_workers = workers;
                m_completion = Task.WhenAll(workers);
                Volatile.Write(ref m_channels, channels);
            }
        }

        private void onItemDroppedFromChannel(TValue obj)
        {
            OnItemDropped?.Invoke(obj);
        }

        private void onStatisticsReported(CoalescingStatistics _)
        {
            Action<CoalescingStatistics> handlers = StatisticsReported;
            if (handlers == null)
            {
                return;
            }

            long now = DateTime.UtcNow.Ticks;
            long nextReport = Volatile.Read(ref m_nextStatisticsReportTimestamp);
            if (now < nextReport ||
                Interlocked.CompareExchange(ref m_nextStatisticsReportTimestamp,
                                            now + StatisticsReportInterval.Ticks,
                                            nextReport) != nextReport)
            {
                return;
            }

            CoalescingStatistics statistics = Statistics;
            foreach (Action<CoalescingStatistics> handler in handlers.GetInvocationList())
            {
                try
                {
                    handler(statistics);
                }
                catch (Exception)
                {
                }
            }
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

            ensureInitialized();

            TKey key = m_keySelector(item);
            if (key == null)
            {
                throw new ArgumentNullException(nameof(key));
            }

            int workerIndex = m_workerSelector(key);
            if ((uint)workerIndex >= (uint)NumberOfWorkers)
            {
                throw new InvalidOperationException($"Worker selector returned {workerIndex}; expected a value from 0 through {NumberOfWorkers - 1}.");
            }

            return m_channels[workerIndex].TryWrite(item);
        }

        public void Complete()
        {
            if (Interlocked.Exchange(ref m_completed, 1) != 0)
            {
                return;
            }

            ensureInitialized();

            foreach (CoalescingChannel<TKey, TValue> channel in m_channels)
            {
                channel.Complete();
            }
        }

        public async ValueTask DisposeAsync()
        {
            Complete();
            await Completion.ConfigureAwait(false);
        }

        private int positiveHash(TKey key) => m_keyComparer.GetHashCode(key) & 0x7FFFFFFF;

        private async Task consume(CoalescingChannel<TKey, TValue> channel, int workerIndex)
        {
            await foreach (TValue item in channel.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    m_sink(item);
                }
                catch (Exception)
                {
                }
            }
        }

        private async Task consumeAsync(CoalescingChannel<TKey, TValue> channel, int workerIndex)
        {
            await foreach (TValue item in channel.ReadAllAsync().ConfigureAwait(false))
            {
                try
                {
                    await m_asyncSink(item);
                }
                catch (Exception)
                {
                }
            }
        }
    }
}
