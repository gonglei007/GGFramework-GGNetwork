using System;
using System.Collections.Generic;

namespace GGFramework.GGNetwork.Outbox
{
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
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in restored)
            {
                Validate(item);
                if (seen.Add(key(item))) rows.Add(item);
            }
            Trim(rows);
        }

        void Validate(T item)
        {
            if (item == null || string.IsNullOrEmpty(key(item))) throw new ArgumentException("Missing message ID.");
        }

        void Commit(List<T> next)
        {
            persist(next.AsReadOnly());
            rows = next;
        }

        void Trim(List<T> next)
        {
            if (next.Count > capacity) next.RemoveRange(0, next.Count - capacity);
        }

        public bool Enqueue(T item)
        {
            Validate(item);
            if (rows.Exists(row => key(row) == key(item))) return false;
            var next = new List<T>(rows) { item };
            Trim(next);
            Commit(next);
            return true;
        }

        public void Prune(long now)
        {
            var next = rows.FindAll(item => timestamp(item) > now - maxAge);
            if (next.Count != Count) Commit(next);
        }

        public bool Resolve(T sent, bool terminal, double retryAt)
        {
            if (sent == null || !ReferenceEquals(Head, sent)) return false;
            if (terminal)
            {
                var next = new List<T>(rows);
                next.RemoveAt(0);
                Commit(next);
            }
            RetryAt = terminal ? 0 : retryAt;
            return true;
        }
    }
}
