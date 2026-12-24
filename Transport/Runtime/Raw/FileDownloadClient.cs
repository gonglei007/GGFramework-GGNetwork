using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Networking;

namespace GGFramework.GGNetwork.Transport
{
    public sealed class FileDownloadClient : IDisposable
    {
        internal sealed class RequestItem
        {
            public string Url;
            public string SavePath;
            public Action<float> Progress;
            public Action<int> Total;
            public Action<string> Complete;
            public int RetryCount;
            public bool Cancelled;

            public RequestItem(string url, string savepath, Action<float> progress, Action<int> total, Action<string> complete)
            {
                Url = url;
                SavePath = savepath;
                Progress = progress;
                Total = total;
                Complete = complete;
            }
        }

        public sealed class DownloadTask
        {
            internal DownloadTask(RequestItem item) { Item = item; }

            internal readonly RequestItem Item;
            internal bool Finished;
            internal bool HasReservation;
            internal string Rejection;
            internal string TempPath;
            internal UnityWebRequest Request;
            internal double RetryAt;
            internal float LastProgress;

            public bool IsDone { get { lock (Gate) return Finished; } }

            public bool IsCancellationRequested { get { lock (Gate) return Item.Cancelled; } }
            public bool IsWaitingToRetry { get { lock (Gate) return !Finished && !Item.Cancelled && RetryAt > 0; } }

            /// <summary>
            /// Requests cancellation before commit. The path remains reserved until cleanup finishes.
            /// </summary>
            public bool Cancel()
            {
                lock (Gate)
                {
                    if (Finished || Item.Cancelled) return false;
                    Item.Cancelled = true;
                    return true;
                }
            }
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, DownloadTask> Reservations = new Dictionary<string, DownloadTask>(
            Path.DirectorySeparatorChar == '\\' || RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        private readonly HashSet<DownloadTask> tasks = new HashSet<DownloadTask>();
        private readonly List<DownloadTask> updateTasks = new List<DownloadTask>();
        private readonly HttpRequestDriver driver;
        private readonly Func<int> timeoutSeconds;
        private readonly int maxRetries;
        private readonly double retryDelaySeconds;
        private bool disposed;

        /// <summary>Construct a separate download owner on Unity's main thread.</summary>
        public FileDownloadClient(int timeoutSeconds = 25, int maxRetries = 3, double retryDelaySeconds = 3)
            : this(() => timeoutSeconds, maxRetries, retryDelaySeconds)
        {
        }

        internal FileDownloadClient(Func<int> timeoutSeconds, int maxRetries = 3, double retryDelaySeconds = 3)
        {
            if (maxRetries < 0) throw new ArgumentOutOfRangeException(nameof(maxRetries));
            if (retryDelaySeconds < 0 || double.IsNaN(retryDelaySeconds) || double.IsInfinity(retryDelaySeconds))
                throw new ArgumentOutOfRangeException(nameof(retryDelaySeconds));
            this.timeoutSeconds = timeoutSeconds;
            this.maxRetries = maxRetries;
            this.retryDelaySeconds = retryDelaySeconds;
            driver = HttpRequestDriver.Instance;
            disposed = !driver.TrackDownloads(this);
        }

        /// <summary>
        /// Streams into a sibling temporary file and commits only after a successful response.
        /// Completion receives the URL on commit or null on failure, including a busy destination.
        /// Cancellation suppresses completion. Callbacks run on Unity's main thread.
        /// </summary>
        public DownloadTask Download(string url, string downloadPath, Action<float> progress = null,
            Action<int> total = null, Action<string> complete = null)
        {
            var task = new DownloadTask(new RequestItem(url, downloadPath, progress, total, complete));
            try
            {
                if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("Download URL is empty.", nameof(url));
                task.Item.SavePath = Path.GetFullPath(downloadPath);
                if (string.IsNullOrEmpty(Path.GetFileName(task.Item.SavePath)))
                    throw new ArgumentException("Download path must include a filename.", nameof(downloadPath));
            }
            catch (Exception error) when (error is ArgumentException || error is IOException || error is NotSupportedException)
            {
                task.Rejection = error.Message;
            }

            lock (Gate)
            {
                if (!disposed)
                {
                    if (task.Rejection == null)
                    {
                        task.HasReservation = Reservations.TryAdd(task.Item.SavePath, task);
                        if (!task.HasReservation) task.Rejection = "Destination already has a download.";
                    }
                    tasks.Add(task);
                    return task;
                }
                task.Finished = true;
            }

            driver.TryPostRaw(() => Invoke(complete, null));
            return task;
        }

        /// <summary>Cancels all currently submitted downloads, including pending and retrying downloads.</summary>
        public void CancelAll() => CancelAll(dispose: false);

        public void Dispose() => CancelAll(dispose: true);

        private void CancelAll(bool dispose)
        {
            List<DownloadTask> pending = null;
            lock (Gate)
            {
                if (dispose) disposed = true;
                foreach (var task in tasks) task.Item.Cancelled = true;
                if (driver.OnMainThread)
                    pending = new List<DownloadTask>(tasks);
            }
            if (pending == null) return;
            foreach (var task in pending) Finish(task, false);
            UntrackIfDisposed();
        }

        internal void AdvanceDownloads()
        {
            lock (Gate) updateTasks.AddRange(tasks);
            try { foreach (var task in updateTasks) Advance(task); }
            finally { updateTasks.Clear(); }
            UntrackIfDisposed();
        }

        private void UntrackIfDisposed()
        {
            lock (Gate)
            {
                if (!disposed || tasks.Count != 0) return;
            }
            driver.UntrackDownloads(this);
        }

        private void Advance(DownloadTask task)
        {
            if (task.IsDone) return;
            if (task.IsCancellationRequested || task.Rejection != null)
            {
                if (!task.IsCancellationRequested && task.Rejection != null) Debug.LogWarning("[Download] " + task.Rejection);
                Finish(task, false);
                return;
            }

            if (task.Request == null)
            {
                if (Time.realtimeSinceStartupAsDouble >= task.RetryAt)
                {
                    lock (Gate) task.RetryAt = 0;
                    StartTransfer(task);
                }
                return;
            }

            var request = task.Request;
            if (!request.isDone)
            {
                float progress = Mathf.Min(request.downloadProgress, 0.999f);
                if (progress >= 0f && Mathf.Abs(progress - task.LastProgress) > 0.001f)
                {
                    task.LastProgress = progress;
                    Invoke(task.Item.Progress, progress);
                }
                return;
            }

            bool succeeded = request.result == UnityWebRequest.Result.Success && request.responseCode != 206;
            string failure = $"HTTP {request.responseCode}, {request.result}: {request.error}";
            bool hasLength = int.TryParse(request.GetResponseHeader("Content-Length"), out int contentLength);
            CloseRequest(task, abort: false);
            if (hasLength && !task.IsCancellationRequested) Invoke(task.Item.Total, contentLength);
            if (task.IsDone) return;
            if (succeeded || task.IsCancellationRequested)
            {
                Finish(task, succeeded);
                return;
            }

            Exception cleanupError = RemoveTempFile(task);
            if (cleanupError != null || task.Item.RetryCount >= maxRetries)
            {
                Debug.LogError(cleanupError == null ? "[Download] Retries exhausted: " + failure :
                    "[Download] Could not clean up failed transfer: " + cleanupError.Message);
                Finish(task, false);
                return;
            }

            task.Item.RetryCount++;
            lock (Gate) task.RetryAt = Time.realtimeSinceStartupAsDouble + retryDelaySeconds;
            Debug.LogWarning("[Download] Retrying: " + failure);
        }

        private void StartTransfer(DownloadTask task)
        {
            string directory = Path.GetDirectoryName(task.Item.SavePath);
            try
            {
                Directory.CreateDirectory(directory);
                task.TempPath = Path.Combine(directory, ".ggdownload-" + Guid.NewGuid().ToString("N") + ".part");
                task.LastProgress = -1;
                task.Request = new UnityWebRequest(task.Item.Url, UnityWebRequest.kHttpVerbGET);
                task.Request.downloadHandler = new DownloadHandlerFile(task.TempPath) { removeFileOnAbort = true };
                task.Request.timeout = Math.Max(0, timeoutSeconds());
                task.Request.SendWebRequest();
            }
            catch (Exception error)
            {
                Debug.LogError("[Download] Could not start transfer: " + error.Message);
                Finish(task, false);
            }
        }

        private void Finish(DownloadTask task, bool commit)
        {
            if (task.IsDone) return;
            CloseRequest(task, abort: true);

            bool committed = false;
            bool cancelled;
            Exception commitError = null;
            Exception cleanupError;
            lock (Gate)
            {
                if (task.Finished) return;
                cancelled = task.Item.Cancelled;
                if (commit && !cancelled)
                {
                    try
                    {
                        // Both files are on the same volume. Never delete the destination to make room.
                        string destination = task.Item.SavePath;
                        if (File.Exists(destination))
                            File.Replace(task.TempPath, destination, null);
                        else
                            File.Move(task.TempPath, destination);
                        task.TempPath = null;
                        committed = true;
                    }
                    catch (Exception error)
                    {
                        commitError = error;
                    }
                }

                cleanupError = RemoveTempFile(task);
                if (task.HasReservation && Reservations.TryGetValue(task.Item.SavePath, out var owner) &&
                    ReferenceEquals(owner, task)) Reservations.Remove(task.Item.SavePath);
                tasks.Remove(task);
                task.Finished = true;
            }

            if (commitError != null) Debug.LogError("[Download] Could not commit file: " + commitError.Message);
            if (cleanupError != null) Debug.LogWarning("[Download] Could not remove temporary file: " + cleanupError.Message);
            if (cancelled) return;
            if (committed) Invoke(task.Item.Progress, 1f);
            Invoke(task.Item.Complete, committed ? task.Item.Url : null);
        }

        private static void CloseRequest(DownloadTask task, bool abort)
        {
            var request = task.Request;
            task.Request = null;
            if (request == null) return;
            try
            {
                if (abort && !request.isDone) request.Abort();
            }
            catch (Exception error)
            {
                Debug.LogWarning("[Download] Could not abort request: " + error.Message);
            }
            finally
            {
                request.Dispose();
            }
        }

        private static Exception RemoveTempFile(DownloadTask task)
        {
            if (task.TempPath == null) return null;
            try
            {
                File.Delete(task.TempPath);
                task.TempPath = null;
                return null;
            }
            catch (Exception error)
            {
                return error;
            }
        }

        private static void Invoke<T>(Action<T> callback, T value)
        {
            try { callback?.Invoke(value); }
            catch (Exception error) { Debug.LogException(error); }
        }
    }
}
