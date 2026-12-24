using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace GGFramework.GGNetwork.Transport
{
    public sealed class RawHttpClient : IDisposable
    {
        readonly object gate=new object();
        readonly HashSet<RawHttpExchange> exchanges=new HashSet<RawHttpExchange>();
        readonly HttpRequestDriver driver;
        bool disposed;
        int created,started,completed,cancelled,released;
        public int CreatedCount=>Volatile.Read(ref created);
        public int StartedCount=>Volatile.Read(ref started);
        public int CompletedCount=>Volatile.Read(ref completed);
        public int CancelledCount=>Volatile.Read(ref cancelled);
        public int ReleasedNativeCount=>Volatile.Read(ref released);
        public int InFlightCount {get{lock(gate)return exchanges.Count;}}
        public bool IsClosed {get{lock(gate)return disposed||driver.RawClosed;}}
        // Construct on Unity's main thread; prepared descriptors may subsequently be sent/cancelled from workers.
        public RawHttpClient(){driver=HttpRequestDriver.Instance;}
        public RawHttpExchange Create(RawHttpRequest request)
        {
            if(request==null)throw new ArgumentNullException(nameof(request));
            RawHttpExchange exchange;bool tracked;
            lock(gate)
            {
                if(disposed)throw new ObjectDisposedException(nameof(RawHttpClient));
                exchange=new RawHttpExchange(this,driver,request);exchanges.Add(exchange);Interlocked.Increment(ref created);
                // Register before disposal can remove this exchange. Driver cancellation
                // releases its gate before entering the client gate.
                tracked=driver.TrackRaw(exchange);
            }
            if(!tracked)exchange.CancelBeforeNative();
            return exchange;
        }
        internal void Started(){Interlocked.Increment(ref started);}
        internal void Finished(RawHttpExchange exchange,bool wasCancelled,bool nativeReleased)
        {
            lock(gate)exchanges.Remove(exchange);
            if(wasCancelled)Interlocked.Increment(ref cancelled);else Interlocked.Increment(ref completed);
            if(nativeReleased)Interlocked.Increment(ref released);
        }
        public void Dispose()
        {
            RawHttpExchange[] pending;
            lock(gate){if(disposed)return;disposed=true;pending=exchanges.ToArray();}
            foreach(var request in pending)request.Abort();
        }
    }
}
