using System;
using GGFramework.GGNetwork.Transport;
using System.Net;

namespace GGFramework.GGNetwork
{
    public class DownloadSystem : Singleton<DownloadSystem>
    {
        public class RequestItem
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
            private readonly FileDownloadClient.DownloadTask task;

            internal DownloadTask(FileDownloadClient.DownloadTask task) { this.task = task; }

            public bool IsDone => task == null || task.IsDone;
            public bool IsCancellationRequested => task != null && task.IsCancellationRequested;
            public bool Cancel() => task != null && task.Cancel();
        }

        public Action<string, string, bool, Action<bool>> onDialog = null;
        public static int FragmentSize = 1024 * 1024;
        public static int DOWNLOAD_SERVER_DATA_COUNT = 0;
        public static int DOWNLOAD_TIMEOUT = 25000;
        public static bool IgnoreSSLErrors = false;

        private volatile FileDownloadClient client;

        public DownloadSystem()
        {
            // Legacy setting for the .NET stack. UnityWebRequest uses Unity's native stack.
            if (IgnoreSSLErrors)
            {
                ServicePointManager.ServerCertificateValidationCallback = (s, cert, chain, ssl) => true;
            }
        }

        public void Awake() => HttpRequestDriver.EnsureInstance();

        private void OnEnable()
        {
            client = new FileDownloadClient(() => DOWNLOAD_TIMEOUT > 0 ? Math.Max(1, DOWNLOAD_TIMEOUT / 1000) : 0);
        }

        private void OnDisable()
        {
            client?.Dispose();
        }

        public void RequestDownload(string url, string downloadPath, Action<float> progress, Action<int> total, Action<string> complete)
        {
            RequestDownloadTask(url, downloadPath, progress, total, complete);
        }

        public DownloadTask RequestDownloadTask(string url, string downloadPath, Action<float> progress,
            Action<int> total, Action<string> complete)
        {
            var owner = client;
            if (owner != null)
                return new DownloadTask(owner.Download(url, downloadPath, progress, total, complete));
            HttpRequestDriver.Enqueue(() => complete?.Invoke(null));
            return new DownloadTask(null);
        }

        public void ClearDownLoad() => client?.CancelAll();
    }
}
