using System;
using System.Collections.Generic;

namespace GGFramework.GGNetwork.Outbox
{
    public enum EnqueueResult { Added, Duplicate, Full }

    /// <summary>Single-owner FIFO for idempotent reports. The adapter persists a complete
    /// snapshot or throws. It also classifies replies and supplies the time and retry policy.
    /// Records are immutable for the duration of their membership.</summary>
    public sealed class DurableOutbox<T> where T : class
    {
        readonly int capacity;
        readonly long maxAge;
        readonly Func<T, string> key;
        readonly Func<T, long> timestamp;
        readonly Action<IReadOnlyList<T>> persist;
        bool writing;
        List<T> rows = new List<T>();
        public int Count => rows.Count;
        public T Head => Count == 0 ? null : rows[0];
        public double RetryAt { get; private set; }

        public DurableOutbox(IEnumerable<T> restored, int capacity, long maxAge, Func<T, string> key,
            Func<T, long> timestamp, Action<IReadOnlyList<T>> persist)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (maxAge <= 0) throw new ArgumentOutOfRangeException(nameof(maxAge));
            this.capacity = capacity;
            this.maxAge = maxAge;
            this.key = key ?? throw new ArgumentNullException(nameof(key));
            this.timestamp = timestamp ?? throw new ArgumentNullException(nameof(timestamp));
            this.persist = persist ?? throw new ArgumentNullException(nameof(persist));
            if (restored == null) throw new ArgumentNullException(nameof(restored));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in restored)
            {
                Validate(item);
                if (seen.Add(key(item))) rows.Add(item);
            }
            if (rows.Count > capacity)
                throw new ArgumentException("Snapshot exceeds capacity. Migrate or increase capacity before opening.", nameof(restored));
        }

        void Validate(T item)
        {
            if (item == null || string.IsNullOrEmpty(key(item))) throw new ArgumentException("Missing message ID.");
        }

        void Commit(List<T> next)
        {
            if (writing) throw new InvalidOperationException("Reentrant outbox write.");
            writing = true;
            try
            {
                persist(next.AsReadOnly());
                if (next.Count == 0 || !ReferenceEquals(Head, next[0])) RetryAt = 0;
                rows = next;
            }
            finally { writing = false; }
        }

        /// <summary>Returns false for duplicates. A full queue throws instead of losing a pending report.</summary>
        public bool Enqueue(T item)
        {
            var result = TryEnqueue(item);
            if (result == EnqueueResult.Full) throw new InvalidOperationException("Outbox is full.");
            return result == EnqueueResult.Added;
        }

        /// <summary>Rejects overflow without writing. Retain the unsent item on Full.</summary>
        public EnqueueResult TryEnqueue(T item) => Add(item, false, out _);

        /// <summary>Only for a queue of disposable reports. Returns the evicted head after a successful write.</summary>
        public bool EnqueueDroppingOldest(T item, out T evicted) =>
            Add(item, true, out evicted) == EnqueueResult.Added;

        EnqueueResult Add(T item, bool allowDrop, out T evicted)
        {
            evicted = null;
            Validate(item);
            if (rows.Exists(row => key(row) == key(item))) return EnqueueResult.Duplicate;
            bool full = Count == capacity;
            if (full && !allowDrop) return EnqueueResult.Full;
            var removed = full ? Head : null;
            var next = new List<T>(rows);
            if (full) next.RemoveAt(0);
            next.Add(item);
            Commit(next);
            evicted = removed;
            return EnqueueResult.Added;
        }

        public void Prune(long now)
        {
            if (now < long.MinValue + maxAge) return;
            var next = rows.FindAll(item => timestamp(item) > now - maxAge);
            if (next.Count != Count) Commit(next);
        }

        public bool Resolve(T sent, bool terminal, double retryAt)
        {
            if (writing) throw new InvalidOperationException("Reentrant outbox resolve.");
            if (sent == null || !ReferenceEquals(Head, sent)) return false;
            if (terminal)
            {
                var next = new List<T>(rows);
                next.RemoveAt(0);
                Commit(next);
            }
            else RetryAt = retryAt;
            return true;
        }
    }
}
