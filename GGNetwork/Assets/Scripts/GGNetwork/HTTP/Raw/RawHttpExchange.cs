using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace GGFramework.GGNetwork.Transport
{
    public sealed class RawHttpExchange : IDisposable
    {
        readonly RawHttpClient client;
        readonly HttpRequestDriver driver;
        readonly RawHttpRequest descriptor;
        private readonly object cancellationGate = new object();
        readonly TaskCompletionSource<RawHttpResponse> done =
            new TaskCompletionSource<RawHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        UnityWebRequest native;
        UnityWebRequestAsyncOperation operation;
        CancellationTokenRegistration cancellation;
        bool observedDone;
        int sendRequested,terminal,finished,abortRequested;
        public RawHttpResponse Response {get;private set;}
        public bool IsDone=>Volatile.Read(ref finished)!=0;
        public Task<RawHttpResponse> Completion=>done.Task;
        internal RawHttpExchange(RawHttpClient client,HttpRequestDriver driver,RawHttpRequest descriptor)
        {this.client=client;this.driver=driver;this.descriptor=descriptor;}
        public Task<RawHttpResponse> SendAsync(CancellationToken token=default)
        {
            if(Interlocked.CompareExchange(ref sendRequested,1,0)!=0||IsDone)return done.Task;
            if(token.IsCancellationRequested){Abort();return done.Task;}
            var registration = token.Register(Abort);
            bool alreadyTerminal;
            lock (cancellationGate)
            {
                alreadyTerminal = Volatile.Read(ref terminal) != 0;
                if (!alreadyTerminal) cancellation = registration;
            }
            if (alreadyTerminal)
            {
                registration.Dispose();
                return done.Task;
            }
            if(driver.OnMainThread)Begin();
            else if(!driver.TryPostRaw(Begin))Abort();
            return done.Task;
        }
        public IEnumerator Send()
        {
            SendAsync();
            while(!IsDone)yield return null;
        }
        void Begin()
        {
            if (Volatile.Read(ref terminal) != 0) return;
            if(driver.RawClosed||Volatile.Read(ref abortRequested)!=0){CancelOnMain();return;}
            try
            {
                native=descriptor.Build();client.Started();
                operation=native.SendWebRequest();operation.completed+=OnCompleted;
                if(operation.isDone)OnCompleted(operation);
            }
            catch(Exception error){Finish(RawHttpResponse.Failed(descriptor.Url,error.Message));}
        }
        internal void PollCompletion()
        {
            // Main thread only. Give Unity's completion callback one update to run.
            // A missed callback must not leave an already completed request tracked forever.
            var current = operation;
            if (current == null || Volatile.Read(ref terminal) != 0 || !current.isDone) return;
            if (!observedDone) { observedDone = true; return; }
            OnCompleted(current);
        }
        void OnCompleted(AsyncOperation _)
        {
            if (Volatile.Read(ref terminal) != 0) return;
            if (Volatile.Read(ref abortRequested) != 0)
            {
                CancelOnMain();
                return;
            }
            RawHttpResponse snapshot;
            try{snapshot=RawHttpResponse.Capture(native);}
            catch(Exception error){snapshot=RawHttpResponse.Failed(descriptor.Url,error.Message);}
            Finish(snapshot);
        }
        public void Abort()
        {
            Interlocked.Exchange(ref abortRequested,1);
            if(IsDone)return;
            if(driver.OnMainThread)CancelOnMain();
            else driver.TryPostRaw(CancelOnMain);
        }
        internal void CancelBeforeNative(){Finish(RawHttpResponse.Aborted(descriptor.Url));}
        internal void CancelOnMain()
        {
            if(IsDone)return;
            // Detach first: Abort can complete Unity's operation synchronously.
            if(operation!=null)operation.completed-=OnCompleted;
            try { native?.Abort(); }
            finally { Finish(RawHttpResponse.Aborted(descriptor.Url)); }
        }
        void Finish(RawHttpResponse response)
        {
            if(Interlocked.CompareExchange(ref terminal,1,0)!=0)return;
            Response=response;
            if(operation!=null)operation.completed-=OnCompleted;
            bool released=native!=null;
            try{native?.Dispose();}
            finally
            {
                native=null;operation=null;driver.UntrackRaw(this);client.Finished(this,response.Cancelled,released);
                CancellationTokenRegistration registration;
                lock (cancellationGate)
                {
                    registration = cancellation;
                    cancellation = default;
                }
                registration.Dispose();
                Volatile.Write(ref finished, 1);
                if(response.Cancelled)done.TrySetCanceled();else done.TrySetResult(response);
            }
        }
        public void Dispose(){Abort();}
    }
}
